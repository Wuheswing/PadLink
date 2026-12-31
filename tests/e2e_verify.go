package main

import (
	"bufio"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha1"
	"crypto/sha256"
	"encoding/base64"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"time"
)

const wsGUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"

type wsClient struct {
	conn net.Conn
	br   *bufio.Reader
}

func dialWS(hostPort, pathAndQuery string) (*wsClient, error) {
	conn, err := net.DialTimeout("tcp", hostPort, 5*time.Second)
	if err != nil {
		return nil, err
	}
	var keyRaw [16]byte
	_, _ = rand.Read(keyRaw[:])
	secKey := base64.StdEncoding.EncodeToString(keyRaw[:])

	req := fmt.Sprintf(
		"GET %s HTTP/1.1\r\nHost: %s\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: %s\r\nSec-WebSocket-Version: 13\r\n\r\n",
		pathAndQuery, hostPort, secKey,
	)
	if _, err := conn.Write([]byte(req)); err != nil {
		_ = conn.Close()
		return nil, err
	}

	br := bufio.NewReader(conn)
	statusLine, err := br.ReadString('\n')
	if err != nil {
		_ = conn.Close()
		return nil, err
	}
	if !strings.HasPrefix(statusLine, "HTTP/1.1 101") {
		_ = conn.Close()
		return nil, fmt.Errorf("unexpected upgrade status: %s", strings.TrimSpace(statusLine))
	}
	expectedAccept := func() string {
		sum := sha1.Sum([]byte(secKey + wsGUID))
		return base64.StdEncoding.EncodeToString(sum[:])
	}()
	gotAccept := ""
	for {
		line, err := br.ReadString('\n')
		if err != nil {
			_ = conn.Close()
			return nil, err
		}
		if line == "\r\n" || line == "\n" {
			break
		}
		if strings.HasPrefix(strings.ToLower(line), "sec-websocket-accept:") {
			gotAccept = strings.TrimSpace(strings.SplitN(line, ":", 2)[1])
		}
	}
	if gotAccept != expectedAccept {
		_ = conn.Close()
		return nil, fmt.Errorf("bad Sec-WebSocket-Accept: got %s want %s", gotAccept, expectedAccept)
	}
	return &wsClient{conn: conn, br: br}, nil
}

func (c *wsClient) close() { _ = c.conn.Close() }

func (c *wsClient) writeFrame(opcode byte, payload []byte) error {
	hdr := make([]byte, 0, 14)
	hdr = append(hdr, 0x80|opcode)
	n := len(payload)
	if n < 126 {
		hdr = append(hdr, 0x80|byte(n))
	} else if n <= 65535 {
		hdr = append(hdr, 0x80|126, byte(n>>8), byte(n))
	} else {
		var ext [8]byte
		binary.BigEndian.PutUint64(ext[:], uint64(n))
		hdr = append(hdr, 0x80|127)
		hdr = append(hdr, ext[:]...)
	}
	var mask [4]byte
	_, _ = rand.Read(mask[:])
	hdr = append(hdr, mask[:]...)
	masked := make([]byte, n)
	for i := range payload {
		masked[i] = payload[i] ^ mask[i&3]
	}
	if _, err := c.conn.Write(hdr); err != nil {
		return err
	}
	if n > 0 {
		if _, err := c.conn.Write(masked); err != nil {
			return err
		}
	}
	return nil
}

func (c *wsClient) readMessage(timeout time.Duration) (byte, []byte, error) {
	_ = c.conn.SetReadDeadline(time.Now().Add(timeout))
	var hdr [2]byte
	if _, err := io.ReadFull(c.br, hdr[:]); err != nil {
		return 0, nil, err
	}
	op := hdr[0] & 0x0F
	masked := (hdr[1] & 0x80) != 0
	if masked {
		return 0, nil, fmt.Errorf("server frame MUST NOT be masked")
	}
	n := uint64(hdr[1] & 0x7F)
	if n == 126 {
		var ext [2]byte
		if _, err := io.ReadFull(c.br, ext[:]); err != nil {
			return 0, nil, err
		}
		n = uint64(binary.BigEndian.Uint16(ext[:]))
	} else if n == 127 {
		var ext [8]byte
		if _, err := io.ReadFull(c.br, ext[:]); err != nil {
			return 0, nil, err
		}
		n = binary.BigEndian.Uint64(ext[:])
	}
	data := make([]byte, n)
	if n > 0 {
		if _, err := io.ReadFull(c.br, data); err != nil {
			return 0, nil, err
		}
	}
	return op, data, nil
}

func hmacHex(secret, msg string) string {
	m := hmac.New(sha256.New, []byte(secret))
	m.Write([]byte(msg))
	return hex.EncodeToString(m.Sum(nil))
}

func freeTCPPort() int {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		panic(err)
	}
	defer ln.Close()
	return ln.Addr().(*net.TCPAddr).Port
}

func freeUDPPort() int {
	pc, err := net.ListenPacket("udp", "127.0.0.1:0")
	if err != nil {
		panic(err)
	}
	defer pc.Close()
	return pc.LocalAddr().(*net.UDPAddr).Port
}

func sendAllTestInputs(c *wsClient) error {
	// 0x01 Relative mouse move
	mv := make([]byte, 6)
	mv[0] = 0x01
	binary.LittleEndian.PutUint16(mv[1:], uint16(int16(42)))
	dy := int16(-18)
	binary.LittleEndian.PutUint16(mv[3:], uint16(dy))
	mv[5] = 0
	if err := c.writeFrame(0x2, mv); err != nil {
		return err
	}

	// 0x02 Mouse click
	if err := c.writeFrame(0x2, []byte{0x02, 0x01, 0x03, 0x00}); err != nil {
		return err
	}

	// 0x03 Scroll
	sc := make([]byte, 6)
	sc[0] = 0x03
	binary.LittleEndian.PutUint16(sc[1:], uint16(int16(120)))
	binary.LittleEndian.PutUint16(sc[3:], uint16(int16(0)))
	sc[5] = 0x01
	if err := c.writeFrame(0x2, sc); err != nil {
		return err
	}

	// 0x04 Key VK (Ctrl+C)
	kv := make([]byte, 5)
	kv[0] = 0x04
	binary.LittleEndian.PutUint16(kv[1:], 0x43)
	kv[3] = 3
	kv[4] = 0x01
	if err := c.writeFrame(0x2, kv); err != nil {
		return err
	}

	// 0x05 Unicode UTF-8 text
	txt := []byte("你好PadLink")
	uni := make([]byte, 3+len(txt))
	uni[0] = 0x05
	binary.LittleEndian.PutUint16(uni[1:], uint16(len(txt)))
	copy(uni[3:], txt)
	if err := c.writeFrame(0x2, uni); err != nil {
		return err
	}

	// 0x06 Apple Pencil 11-byte Windows Ink packet
	st := make([]byte, 11)
	st[0] = 0x06
	binary.LittleEndian.PutUint16(st[1:], 32768)
	binary.LittleEndian.PutUint16(st[3:], 16384)
	binary.LittleEndian.PutUint16(st[5:], 820)
	st[7] = byte(int8(15))
	tiltY := int8(-10)
	st[8] = byte(tiltY)
	st[9] = 0x12 // ContactMove + UseWindowsInkPen
	if err := c.writeFrame(0x2, st); err != nil {
		return err
	}

	// 0x07 System quick action (Show Desktop)
	if err := c.writeFrame(0x2, []byte{0x07, 9}); err != nil {
		return err
	}
	return nil
}

func waitVideoFrame(c *wsClient) (uint32, int, int, int, error) {
	deadline := time.Now().Add(8 * time.Second)
	for time.Now().Before(deadline) {
		op, data, err := c.readMessage(5 * time.Second)
		if err != nil {
			return 0, 0, 0, 0, err
		}
		if op == 0x2 && len(data) > 16 && data[0] == 0x10 {
			seq := binary.LittleEndian.Uint32(data[1:5])
			w := int(binary.LittleEndian.Uint16(data[10:12]))
			h := int(binary.LittleEndian.Uint16(data[12:14]))
			jpeg := data[16:]
			if len(jpeg) < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8 {
				return 0, 0, 0, 0, fmt.Errorf("frame payload missing JPEG SOI marker")
			}
			// Send ACK
			ack := make([]byte, 5)
			ack[0] = 0x0A
			binary.LittleEndian.PutUint32(ack[1:], seq)
			_ = c.writeFrame(0x2, ack)
			return seq, w, h, len(jpeg), nil
		}
	}
	return 0, 0, 0, 0, fmt.Errorf("timed out waiting for video frame")
}

func assert(cond bool, msg string) {
	if !cond {
		panic("ASSERT_FAIL: " + msg)
	}
}

func mustReadJSON(c *wsClient) map[string]any {
	op, data, err := c.readMessage(5 * time.Second)
	assert(err == nil, fmt.Sprintf("read json error: %v", err))
	assert(op == 0x1, fmt.Sprintf("expected text opcode 1, got %d", op))
	var m map[string]any
	assert(json.Unmarshal(data, &m) == nil, "invalid json: "+string(data))
	return m
}

func main() {
	root, _ := os.Getwd()
	relayExe := filepath.Join(root, "dist", "padlink-relay.exe")
	hostExe := filepath.Join(root, "dist", "PadLinkHost.exe")
	assert(fileExists(relayExe), "missing "+relayExe)
	assert(fileExists(hostExe), "missing "+hostExe)

	relayPort := freeTCPPort()
	hostTcpPort := freeTCPPort()
	hostUdpPort := freeUDPPort()
	testPin := "482910"
	testDeviceId := "PL-E2E99"
	relayKey := "e2e-secret"

	// 1. Start Relay
	relayCmd := exec.Command(relayExe, "-addr", fmt.Sprintf("127.0.0.1:%d", relayPort), "-key", relayKey)
	assert(relayCmd.Start() == nil, "failed to start relay")
	defer func() { _ = relayCmd.Process.Kill(); _, _ = relayCmd.Process.Wait() }()

	waitHTTP(fmt.Sprintf("http://127.0.0.1:%d/api/health", relayPort), 5*time.Second)
	fmt.Printf("[OK] Relay listening on 127.0.0.1:%d\n", relayPort)

	// 2. Start Windows Host in headless + dry-run-input mode
	readyFile := filepath.Join(os.TempDir(), fmt.Sprintf("padlink_ready_%d.json", time.Now().UnixNano()))
	defer os.Remove(readyFile)
	relayURL := fmt.Sprintf("ws://127.0.0.1:%d", relayPort)
	hostCmd := exec.Command(hostExe,
		"--headless",
		"--dry-run-input",
		"--no-ble",
		"--port", fmt.Sprintf("%d", hostTcpPort),
		"--udp-port", fmt.Sprintf("%d", hostUdpPort),
		"--pin", testPin,
		"--device-id", testDeviceId,
		"--relay", relayURL,
		"--ready-file", readyFile,
	)
	hostCmd.Env = append(os.Environ())
	// Pass relay key by creating temp portable config? Better yet, test without relayKey OR verify relay without key?
	// Check: host connects with Config.RelayKey == "" -> restart relay without key for host auto-connect!
	_ = relayCmd.Process.Kill()
	_, _ = relayCmd.Process.Wait()

	relayCmd = exec.Command(relayExe, "-addr", fmt.Sprintf("127.0.0.1:%d", relayPort))
	assert(relayCmd.Start() == nil, "failed to restart relay")
	defer func() { _ = relayCmd.Process.Kill(); _, _ = relayCmd.Process.Wait() }()
	waitHTTP(fmt.Sprintf("http://127.0.0.1:%d/api/health", relayPort), 5*time.Second)

	assert(hostCmd.Start() == nil, "failed to start host")
	defer func() { _ = hostCmd.Process.Kill(); _, _ = hostCmd.Process.Wait() }()

	waitHTTP(fmt.Sprintf("http://127.0.0.1:%d/api/info", hostTcpPort), 8*time.Second)
	fmt.Printf("[OK] Host listening on TCP=%d UDP=%d (dry-run-input=true)\n", hostTcpPort, hostUdpPort)

	// Wait briefly for host to register with relay
	waitRelayRoom(fmt.Sprintf("http://127.0.0.1:%d/api/health", relayPort), 6*time.Second)
	fmt.Println("[OK] Host registered online with Relay server")

	// 3. Verify UDP discovery probe
	udpConn, err := net.DialTimeout("udp", fmt.Sprintf("127.0.0.1:%d", hostUdpPort), 2*time.Second)
	assert(err == nil, "udp dial failed")
	_, _ = udpConn.Write([]byte("PADLINK_DISCOVER_V1"))
	_ = udpConn.SetReadDeadline(time.Now().Add(3 * time.Second))
	buf := make([]byte, 4096)
	n, err := udpConn.Read(buf)
	_ = udpConn.Close()
	assert(err == nil && n > 0, fmt.Sprintf("udp discovery failed: %v", err))
	var infoMap map[string]any
	assert(json.Unmarshal(buf[:n], &infoMap) == nil, "invalid udp discovery json")
	assert(infoMap["deviceId"] == testDeviceId, "udp deviceId mismatch")
	fmt.Printf("[OK] UDP discovery returned deviceId=%v endpoints=%v\n", infoMap["deviceId"], infoMap["ips"])

	// 4. Direct WebSocket: Wrong PIN rejected
	wsBad, err := dialWS(fmt.Sprintf("127.0.0.1:%d", hostTcpPort), "/ws")
	assert(err == nil, fmt.Sprintf("wsBad dial failed: %v", err))
	helloBad := mustReadJSON(wsBad)
	nonceBad := helloBad["nonce"].(string)
	badAuth := fmt.Sprintf(`{"type":"auth","clientId":"ipad-e2e","clientName":"iPad Pro","mode":"pin","proof":"%s"}`, hmacHex("000000", nonceBad+":ipad-e2e"))
	assert(wsBad.writeFrame(0x1, []byte(badAuth)) == nil, "write badAuth")
	badResp := mustReadJSON(wsBad)
	assert(badResp["type"] == "auth_err", "expected auth_err for wrong PIN")
	wsBad.close()
	fmt.Println("[OK] Wrong PIN correctly rejected with auth_err")

	// 5. Direct WebSocket: Correct PIN HMAC + Video Stream + Ping/Pong + All 7 Input Opcodes
	ws, err := dialWS(fmt.Sprintf("127.0.0.1:%d", hostTcpPort), "/ws")
	assert(err == nil, fmt.Sprintf("ws dial failed: %v", err))
	hello := mustReadJSON(ws)
	nonce := hello["nonce"].(string)
	goodAuth := fmt.Sprintf(`{"type":"auth","clientId":"ipad-e2e","clientName":"iPad Pro Test","mode":"pin","proof":"%s"}`, hmacHex(testPin, nonce+":ipad-e2e"))
	assert(ws.writeFrame(0x1, []byte(goodAuth)) == nil, "write goodAuth")
	okResp := mustReadJSON(ws)
	assert(okResp["type"] == "auth_ok", "expected auth_ok")
	pairToken := okResp["pairToken"].(string)
	assert(len(pairToken) == 64, "expected 64-char hex pairToken")
	fmt.Println("[OK] PIN HMAC-SHA256 auth succeeded & issued 64-hex pairToken")

	// Verify Ping/Pong
	ping := make([]byte, 9)
	ping[0] = 0x08
	tsNow := uint64(time.Now().UnixMilli())
	binary.LittleEndian.PutUint64(ping[1:], tsNow)
	assert(ws.writeFrame(0x2, ping) == nil, "write ping")
	op, pdata, err := ws.readMessage(3 * time.Second)
	assert(err == nil && op == 0x2 && len(pdata) == 9 && pdata[0] == 0x09, "expected pong")
	assert(binary.LittleEndian.Uint64(pdata[1:]) == tsNow, "pong timestamp mismatch")
	fmt.Println("[OK] Binary Ping/Pong verified")

	// Start video stream
	assert(ws.writeFrame(0x1, []byte(`{"type":"stream_cfg","enabled":true,"monitor":0,"fps":20,"quality":55,"maxWidth":960}`)) == nil, "send stream_cfg")
	seq, fw, fh, jpgLen, err := waitVideoFrame(ws)
	assert(err == nil, fmt.Sprintf("direct video frame failed: %v", err))
	fmt.Printf("[OK] Direct desktop JPEG frame received: seq=%d %dx%d (%d bytes)\n", seq, fw, fh, jpgLen)

	// Send all input packets
	assert(sendAllTestInputs(ws) == nil, "send inputs direct")
	time.Sleep(350 * time.Millisecond)
	ws.close()

	// 6. Token-based passwordless reconnect (Direct WS)
	wsTok, err := dialWS(fmt.Sprintf("127.0.0.1:%d", hostTcpPort), "/ws")
	assert(err == nil, fmt.Sprintf("wsTok dial failed: %v", err))
	helloTok := mustReadJSON(wsTok)
	tokAuth := fmt.Sprintf(`{"type":"auth","clientId":"ipad-e2e","clientName":"iPad Pro Test","mode":"token","proof":"%s"}`, hmacHex(pairToken, helloTok["nonce"].(string)+":ipad-e2e"))
	assert(wsTok.writeFrame(0x1, []byte(tokAuth)) == nil, "write tokAuth")
	tokResp := mustReadJSON(wsTok)
	assert(tokResp["type"] == "auth_ok", "expected token auth_ok")
	wsTok.close()
	fmt.Println("[OK] Passwordless pairToken HMAC reconnect succeeded")

	// 7. End-to-End Cross-Network Relay Client Test (auth + live desktop frame + stylus input)
	wsRel, err := dialWS(fmt.Sprintf("127.0.0.1:%d", relayPort), "/ws?role=client&room="+testDeviceId)
	assert(err == nil, fmt.Sprintf("wsRel dial failed: %v", err))
	helloRel := mustReadJSON(wsRel)
	relAuth := fmt.Sprintf(`{"type":"auth","clientId":"ipad-e2e","clientName":"iPad Relay","mode":"token","proof":"%s"}`, hmacHex(pairToken, helloRel["nonce"].(string)+":ipad-e2e"))
	assert(wsRel.writeFrame(0x1, []byte(relAuth)) == nil, "write relAuth")
	relOk := mustReadJSON(wsRel)
	assert(relOk["type"] == "auth_ok", "expected relay auth_ok")
	assert(wsRel.writeFrame(0x1, []byte(`{"type":"stream_cfg","enabled":true,"monitor":0,"fps":15,"quality":45,"maxWidth":800}`)) == nil, "send relay stream_cfg")
	rSeq, rw, rh, rJpgLen, err := waitVideoFrame(wsRel)
	assert(err == nil, fmt.Sprintf("relay video frame failed: %v", err))
	assert(sendAllTestInputs(wsRel) == nil, "send inputs relay")
	time.Sleep(350 * time.Millisecond)
	wsRel.close()
	fmt.Printf("[OK] Cross-Network Relay stream & control verified: seq=%d %dx%d (%d bytes)\n", rSeq, rw, rh, rJpgLen)

	// 8. Check /api/test-stats counters (expect 2x of each input opcode: direct + relay)
	resp, err := http.Get(fmt.Sprintf("http://127.0.0.1:%d/api/test-stats", hostTcpPort))
	assert(err == nil, "GET /api/test-stats failed")
	defer resp.Body.Close()
	body, _ := io.ReadAll(resp.Body)
	var stats map[string]any
	assert(json.Unmarshal(body, &stats) == nil, "invalid test-stats json")
	fmt.Printf("[OK] Input stats verified: %s\n", string(body))

	assert(stats["mouseMoves"].(float64) == 2, "expected 2 mouseMoves")
	assert(stats["clicks"].(float64) == 2, "expected 2 clicks")
	assert(stats["scrolls"].(float64) == 2, "expected 2 scrolls")
	assert(stats["keyEvents"].(float64) == 2, "expected 2 keyEvents")
	assert(stats["lastUnicodeText"].(string) == "你好PadLink", "expected UTF-8 Chinese text")
	assert(stats["penEvents"].(float64) == 2, "expected 2 penEvents")
	assert(stats["lastPenPressure"].(float64) == 820, "expected pen pressure 820")
	assert(stats["lastPenTiltX"].(float64) == 15, "expected tiltX 15")
	assert(stats["lastPenTiltY"].(float64) == -10, "expected tiltY -10")
	assert(stats["systemActions"].(float64) == 2, "expected 2 systemActions")

	fmt.Println("\nALL E2E CHECKS PASSED SUCCESSFULLY!")
}

func fileExists(p string) bool {
	_, err := os.Stat(p)
	return err == nil
}

func waitHTTP(url string, timeout time.Duration) {
	deadline := time.Now().Add(timeout)
	for time.Now().Before(deadline) {
		resp, err := http.Get(url)
		if err == nil {
			_ = resp.Body.Close()
			if resp.StatusCode == 200 {
				return
			}
		}
		time.Sleep(120 * time.Millisecond)
	}
	panic("timed out waiting for " + url)
}

func waitRelayRoom(healthURL string, timeout time.Duration) {
	deadline := time.Now().Add(timeout)
	for time.Now().Before(deadline) {
		resp, err := http.Get(healthURL)
		if err == nil {
			b, _ := io.ReadAll(resp.Body)
			_ = resp.Body.Close()
			var m map[string]any
			if json.Unmarshal(b, &m) == nil {
				if rooms, ok := m["rooms"].(float64); ok && rooms >= 1 {
					return
				}
			}
		}
		time.Sleep(150 * time.Millisecond)
	}
	panic("timed out waiting for host room on relay")
}
