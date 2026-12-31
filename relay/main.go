package main

import (
	"bufio"
	"crypto/rand"
	"crypto/sha1"
	"crypto/subtle"
	"encoding/base64"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"strings"
	"sync"
	"time"
)

const wsGUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"

type wsConn struct {
	netConn net.Conn
	br      *bufio.Reader
	writeMu sync.Mutex
	closed  bool
	closeMu sync.Mutex
}

func newWSConn(c net.Conn, br *bufio.Reader) *wsConn {
	if tc, ok := c.(*net.TCPConn); ok {
		_ = tc.SetNoDelay(true)
	}
	return &wsConn{netConn: c, br: br}
}

func (w *wsConn) close() {
	w.closeMu.Lock()
	if !w.closed {
		w.closed = true
		_ = w.netConn.Close()
	}
	w.closeMu.Unlock()
}

func (w *wsConn) writeFrame(opcode byte, payload []byte) error {
	w.writeMu.Lock()
	defer w.writeMu.Unlock()

	header := make([]byte, 0, 10)
	header = append(header, 0x80|opcode)
	n := len(payload)
	if n < 126 {
		header = append(header, byte(n))
	} else if n <= 65535 {
		header = append(header, 126, byte(n>>8), byte(n))
	} else {
		var ext [8]byte
		binary.BigEndian.PutUint64(ext[:], uint64(n))
		header = append(header, 127)
		header = append(header, ext[:]...)
	}

	_ = w.netConn.SetWriteDeadline(time.Now().Add(15 * time.Second))
	if _, err := w.netConn.Write(header); err != nil {
		return err
	}
	if n > 0 {
		if _, err := w.netConn.Write(payload); err != nil {
			return err
		}
	}
	return nil
}

func (w *wsConn) writeText(s string) error {
	return w.writeFrame(0x1, []byte(s))
}

func (w *wsConn) readMessage() (byte, []byte, error) {
	var msgOpcode byte
	var msgBuf []byte
	const maxMessageSize = 16 * 1024 * 1024

	for {
		var hdr [2]byte
		if _, err := io.ReadFull(w.br, hdr[:]); err != nil {
			return 0, nil, err
		}
		fin := (hdr[0] & 0x80) != 0
		opcode := hdr[0] & 0x0F
		masked := (hdr[1] & 0x80) != 0
		payloadLen := uint64(hdr[1] & 0x7F)

		if payloadLen == 126 {
			var ext [2]byte
			if _, err := io.ReadFull(w.br, ext[:]); err != nil {
				return 0, nil, err
			}
			payloadLen = uint64(binary.BigEndian.Uint16(ext[:]))
		} else if payloadLen == 127 {
			var ext [8]byte
			if _, err := io.ReadFull(w.br, ext[:]); err != nil {
				return 0, nil, err
			}
			payloadLen = binary.BigEndian.Uint64(ext[:])
		}
		if payloadLen > maxMessageSize {
			return 0, nil, errors.New("frame exceeds max size")
		}

		var maskKey [4]byte
		if masked {
			if _, err := io.ReadFull(w.br, maskKey[:]); err != nil {
				return 0, nil, err
			}
		}

		data := make([]byte, payloadLen)
		if payloadLen > 0 {
			if _, err := io.ReadFull(w.br, data); err != nil {
				return 0, nil, err
			}
			if masked {
				for i := range data {
					data[i] ^= maskKey[i&3]
				}
			}
		}

		// Control frames
		if opcode == 0x8 {
			_ = w.writeFrame(0x8, nil)
			return 0x8, nil, io.EOF
		}
		if opcode == 0x9 {
			_ = w.writeFrame(0xA, data)
			continue
		}
		if opcode == 0xA {
			continue
		}

		if opcode != 0x0 {
			msgOpcode = opcode
			msgBuf = data
		} else {
			if uint64(len(msgBuf))+payloadLen > maxMessageSize {
				return 0, nil, errors.New("fragmented message exceeds max size")
			}
			msgBuf = append(msgBuf, data...)
		}

		if fin {
			return msgOpcode, msgBuf, nil
		}
	}
}

func acceptWebSocket(w http.ResponseWriter, r *http.Request) (*wsConn, error) {
	if !strings.EqualFold(r.Header.Get("Upgrade"), "websocket") {
		http.Error(w, "websocket upgrade required", http.StatusUpgradeRequired)
		return nil, errors.New("missing websocket upgrade")
	}
	key := strings.TrimSpace(r.Header.Get("Sec-WebSocket-Key"))
	if key == "" {
		http.Error(w, "missing Sec-WebSocket-Key", http.StatusBadRequest)
		return nil, errors.New("missing Sec-WebSocket-Key")
	}
	h := sha1.Sum([]byte(key + wsGUID))
	accept := base64.StdEncoding.EncodeToString(h[:])

	hj, ok := w.(http.Hijacker)
	if !ok {
		http.Error(w, "hijack not supported", http.StatusInternalServerError)
		return nil, errors.New("hijack unsupported")
	}
	netConn, brw, err := hj.Hijack()
	if err != nil {
		return nil, err
	}

	resp := "HTTP/1.1 101 Switching Protocols\r\n" +
		"Upgrade: websocket\r\n" +
		"Connection: Upgrade\r\n" +
		"Sec-WebSocket-Accept: " + accept + "\r\n\r\n"
	if _, err := netConn.Write([]byte(resp)); err != nil {
		_ = netConn.Close()
		return nil, err
	}

	return newWSConn(netConn, brw.Reader), nil
}

type pendingClient struct {
	sessionID string
	room      string
	conn      *wsConn
	ch        chan *wsConn
}

type roomEntry struct {
	hostCtrl *wsConn
	pending  map[string]*pendingClient
}

type relayHub struct {
	mu      sync.Mutex
	rooms   map[string]*roomEntry
	apiKey  string
	started time.Time
}

func newRelayHub(apiKey string) *relayHub {
	return &relayHub{
		rooms:   make(map[string]*roomEntry),
		apiKey:  strings.TrimSpace(apiKey),
		started: time.Now(),
	}
}

func (h *relayHub) checkKey(provided string) bool {
	if h.apiKey == "" {
		return true
	}
	a := []byte(h.apiKey)
	b := []byte(strings.TrimSpace(provided))
	return len(a) == len(b) && subtle.ConstantTimeCompare(a, b) == 1
}

func (h *relayHub) randomID() string {
	var b [12]byte
	_, _ = rand.Read(b[:])
	return hex.EncodeToString(b[:])
}

func (h *relayHub) handleHealth(w http.ResponseWriter, r *http.Request) {
	h.mu.Lock()
	onlineRooms := 0
	pendingCount := 0
	for _, rm := range h.rooms {
		if rm.hostCtrl != nil {
			onlineRooms++
		}
		pendingCount += len(rm.pending)
	}
	h.mu.Unlock()

	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	_ = json.NewEncoder(w).Encode(map[string]any{
		"ok":       true,
		"rooms":    onlineRooms,
		"pending":  pendingCount,
		"uptimeS":  int64(time.Since(h.started).Seconds()),
		"authKey":  h.apiKey != "",
		"protocol": "padlink-relay-v1",
	})
}

func (h *relayHub) handleWS(w http.ResponseWriter, r *http.Request) {
	q := r.URL.Query()
	role := strings.TrimSpace(q.Get("role"))
	room := strings.ToUpper(strings.TrimSpace(q.Get("room")))
	key := q.Get("key")
	if key == "" {
		key = r.Header.Get("X-PadLink-Key")
	}
	if !h.checkKey(key) {
		http.Error(w, "invalid relay key", http.StatusForbidden)
		return
	}
	if room == "" || len(room) > 64 {
		http.Error(w, "invalid room", http.StatusBadRequest)
		return
	}

	ws, err := acceptWebSocket(w, r)
	if err != nil {
		return
	}

	switch role {
	case "host_ctrl":
		h.serveHostCtrl(room, ws)
	case "host_worker":
		sid := strings.TrimSpace(q.Get("sessionId"))
		h.serveHostWorker(room, sid, ws)
	case "client":
		h.serveClient(room, ws)
	default:
		_ = ws.writeText(`{"type":"relay_err","reason":"invalid role"}`)
		ws.close()
	}
}

func (h *relayHub) serveHostCtrl(room string, ws *wsConn) {
	h.mu.Lock()
	rm, ok := h.rooms[room]
	if !ok {
		rm = &roomEntry{pending: make(map[string]*pendingClient)}
		h.rooms[room] = rm
	}
	if rm.hostCtrl != nil && rm.hostCtrl != ws {
		rm.hostCtrl.close()
	}
	rm.hostCtrl = ws
	h.mu.Unlock()

	log.Printf("[relay] host online room=%s", room)
	_ = ws.writeText(fmt.Sprintf(`{"type":"relay_ready","room":%q}`, room))

	// Keepalive ping goroutine
	done := make(chan struct{})
	go func() {
		ticker := time.NewTicker(20 * time.Second)
		defer ticker.Stop()
		for {
			select {
			case <-done:
				return
			case <-ticker.C:
				if err := ws.writeFrame(0x9, []byte("pl")); err != nil {
					ws.close()
					return
				}
			}
		}
	}()

	defer func() {
		close(done)
		ws.close()
		h.mu.Lock()
		if cur, ok := h.rooms[room]; ok && cur.hostCtrl == ws {
			cur.hostCtrl = nil
			for sid, pc := range cur.pending {
				delete(cur.pending, sid)
				close(pc.ch)
			}
			if len(cur.pending) == 0 {
				delete(h.rooms, room)
			}
		}
		h.mu.Unlock()
		log.Printf("[relay] host offline room=%s", room)
	}()

	for {
		_ = ws.netConn.SetReadDeadline(time.Now().Add(90 * time.Second))
		_, _, err := ws.readMessage()
		if err != nil {
			return
		}
	}
}

func (h *relayHub) serveClient(room string, clientWS *wsConn) {
	sid := h.randomID()
	pc := &pendingClient{
		sessionID: sid,
		room:      room,
		conn:      clientWS,
		ch:        make(chan *wsConn, 1),
	}

	h.mu.Lock()
	rm, ok := h.rooms[room]
	if !ok || rm.hostCtrl == nil {
		h.mu.Unlock()
		_ = clientWS.writeText(`{"type":"auth_err","reason":"目标电脑当前未连接到中继服务器"}`)
		clientWS.close()
		return
	}
	if len(rm.pending) >= 8 {
		h.mu.Unlock()
		_ = clientWS.writeText(`{"type":"auth_err","reason":"当前等待连接过多，请稍后重试"}`)
		clientWS.close()
		return
	}
	rm.pending[sid] = pc
	ctrl := rm.hostCtrl
	h.mu.Unlock()

	msg := fmt.Sprintf(`{"type":"incoming_client","sessionId":%q,"room":%q}`, sid, room)
	if err := ctrl.writeText(msg); err != nil {
		h.removePending(room, sid)
		_ = clientWS.writeText(`{"type":"auth_err","reason":"目标电脑控制通道断开"}`)
		clientWS.close()
		return
	}

	log.Printf("[relay] client waiting room=%s session=%s", room, sid)

	select {
	case workerWS, ok := <-pc.ch:
		if !ok || workerWS == nil {
			_ = clientWS.writeText(`{"type":"auth_err","reason":"目标电脑离线"}`)
			clientWS.close()
			return
		}
		log.Printf("[relay] bridged room=%s session=%s", room, sid)
		spliceWebSockets(clientWS, workerWS)
		log.Printf("[relay] closed bridge room=%s session=%s", room, sid)
	case <-time.After(15 * time.Second):
		h.removePending(room, sid)
		_ = clientWS.writeText(`{"type":"auth_err","reason":"等待目标电脑响应超时"}`)
		clientWS.close()
	}
}

func (h *relayHub) serveHostWorker(room string, sid string, workerWS *wsConn) {
	if sid == "" {
		workerWS.close()
		return
	}

	h.mu.Lock()
	rm, ok := h.rooms[room]
	if !ok {
		h.mu.Unlock()
		workerWS.close()
		return
	}
	pc, ok := rm.pending[sid]
	if !ok {
		h.mu.Unlock()
		workerWS.close()
		return
	}
	delete(rm.pending, sid)
	h.mu.Unlock()

	pc.ch <- workerWS
	// Wait until client side completes spliceWebSockets; don't close workerWS here.
}

func (h *relayHub) removePending(room, sid string) {
	h.mu.Lock()
	if rm, ok := h.rooms[room]; ok {
		delete(rm.pending, sid)
		if rm.hostCtrl == nil && len(rm.pending) == 0 {
			delete(h.rooms, room)
		}
	}
	h.mu.Unlock()
}

func spliceWebSockets(a, b *wsConn) {
	var wg sync.WaitGroup
	wg.Add(2)

	pipe := func(src, dst *wsConn) {
		defer wg.Done()
		defer func() {
			src.close()
			dst.close()
		}()
		for {
			_ = src.netConn.SetReadDeadline(time.Now().Add(90 * time.Second))
			op, data, err := src.readMessage()
			if err != nil {
				return
			}
			if op == 0x1 || op == 0x2 {
				if err := dst.writeFrame(op, data); err != nil {
					return
				}
			}
		}
	}

	go pipe(a, b)
	go pipe(b, a)
	wg.Wait()
}

func main() {
	defaultAddr := os.Getenv("PADLINK_RELAY_ADDR")
	if defaultAddr == "" {
		defaultAddr = ":9875"
	}
	defaultKey := os.Getenv("PADLINK_RELAY_KEY")

	addr := flag.String("addr", defaultAddr, "listen address (e.g. :9875 or 127.0.0.1:9875)")
	key := flag.String("key", defaultKey, "optional shared relay access key")
	flag.Parse()

	hub := newRelayHub(*key)
	mux := http.NewServeMux()
	mux.HandleFunc("/api/health", hub.handleHealth)
	mux.HandleFunc("/ws", hub.handleWS)
	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/" {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Type", "text/plain; charset=utf-8")
		_, _ = io.WriteString(w, "PadLink Cross-Network Relay Server v1\nGET /api/health\nGET /ws?role=host_ctrl|host_worker|client&room=<DEVICE_ID>\n")
	})

	srv := &http.Server{
		Addr:              *addr,
		Handler:           mux,
		ReadHeaderTimeout: 10 * time.Second,
	}

	log.Printf("PadLink Relay listening on %s (keyRequired=%v)", *addr, *key != "")
	if err := srv.ListenAndServe(); err != nil && !errors.Is(err, http.ErrServerClosed) {
		log.Fatalf("relay server failed: %v", err)
	}
}
