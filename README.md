# PadLink 灵控 — iPad 跨通道远程控制电脑套件

**PadLink（灵控）** 是一套专为 **iPad（iPadOS 17+，兼顾 iPhone）↔ Windows 10/11 电脑** 打造的低延迟远程控制套件，支持 **全能双模** 与 **多通道自适应连接**：

- **实时远程桌面同屏模式**（网络通道）：在 iPad 上实时观看电脑屏幕，支持 **直触操作 / 虚拟触控指针** 切换、1x–5x 捏合缩放、双指平滑滚动、多显示器切换与 **Apple Pencil 屏幕原位 Windows Ink 压感书写**。
- **多指手势触控板模式**（全通道，含纯蓝牙 BLE）：单指速度加速移动/点击/双击长按拖动、双指右键/平滑滚轮、双指捏合缩放（`Ctrl+Wheel`）、三指上/下/左/右切换任务视图/显示桌面/虚拟桌面，底部独立物理感左/中/右键条。
- **Apple Pencil 压感数位板模式**（全通道，含纯蓝牙 BLE）：11 字节紧凑报文（可单次写入 BLE 特征），完整透传 **0–1024 级压感、X/Y 倾斜角（±90°）、悬停预览、双击笔身切橡皮、防手掌误触** 与 **Windows Ink 原生合成笔 / 绝对鼠标** 双模式，附左侧高频绘图快捷键（撤销/重做/笔刷缩放/取色）。
- **全键盘透传与中文输入**：可折叠 Windows 功能键栏（`Ctrl`/`Alt`/`Shift`/`Win` 轻点粘滞 & 双击锁定、`F1–F12`、方向键、常用组合键与媒体/锁屏/截图快捷动作）、中文 UTF-8 文本框直发，并原生捕获 **iPad 妙控键盘 / 蓝牙外接键盘**（支持 `Cmd → Ctrl` 自动映射）。

---

## 支持的连接方式

| 连接方式 | 适用场景 | 远程画面 | 触控板 / 键盘 / Apple Pencil |
| :--- | :--- | :---: | :---: |
| **USB 有线 / 热点直连** (`172.20.10.x` / `192.168.137.x`) | 外出无路由器，iPad 开热点/插线共享网络，延迟最低 | 支持 | 支持 |
| **同一 Wi-Fi / 局域网** (Bonjour `_padlink._tcp` + UDP `9871`) | 家里或办公室同一局域网，打开即自动发现 | 支持 | 支持 |
| **Tailscale / ZeroTier / 公网 IP** (`100.x.y.z` 等) | 异地虚拟组网或有公网/DDNS，手动直连 | 支持 | 支持 |
| **跨网自建中继 Relay** (`padlink-relay`) | 双端均无公网 IP 且未装组网工具 | 支持 | 支持 |
| **蓝牙 BLE (GATT)** (`D8F10001-...`) | 无任何网络时近场直连，或网络断开时自动无缝降级接管 | 物理带宽不支持 | **支持（含 60Hz+ 压感笔）** |

> 安全性：所有通道均采用 **16 字节随机 Nonce + HMAC-SHA256** 挑战-响应鉴权，未认证客户端无法接收画面或注入任何按键/鼠标事件；首次配对后颁发 64 位随机 `pairToken`，后续免密重连并可在 Windows 端一键撤销。

---

## 目录结构

```text
PadLink/
├── dist/
│   ├── PadLinkHost.exe             # Windows 10/11 原生单文件托盘被控端（零外部依赖）
│   ├── padlink-relay.exe           # Windows 版自建跨网中继服务器
│   └── padlink-relay-linux-amd64   # Linux VPS 版自建跨网中继服务器
├── windows-host/                   # C# (.NET Framework 4.8 + WinRT BLE + Win32 Ink) 源码
├── relay/                          # 纯 Go 标准库零依赖跨网中继服务器源码
├── ios-ipad/                       # SwiftUI + UIKit 原生 iPadOS 17+ 客户端（XcodeGen）
├── tests/
│   └── e2e_verify.go               # 全链路自动化集成测试（UDP/WS/Relay/画面/输入）
├── .github/workflows/build-ipa.yml # GitHub Actions 云端打包未签名 .ipa 工作流
└── build-all.ps1                   # 一键编译 + 自检 + E2E 端到端验证脚本
```

---

## 快速开始

### 1. 运行 Windows 被控端
1. 直接双击运行 [`dist/PadLinkHost.exe`](./dist/PadLinkHost.exe)（首次启动若 Windows 防火墙弹窗，请勾选「专用网络」并点击「允许访问」，以放行 TCP `9870` / UDP `9871`）。
2. 控制面板会显示：
   - **离线生成的配对二维码** 与 **6 位安全 PIN 配对码**（支持一键复制 `padlink://pair?...` 链接与刷新 PIN）。
   - **多通道连接状态卡片**：自动归类显示蓝牙 BLE 状态、USB/热点直连、同一 Wi-Fi、Tailscale 地址。
   - **跨网中继配置**：如需外网无组网控制，部署 `padlink-relay` 后填入 `wss://你的域名` 并勾选启用即可。
3. 点击「最小化到托盘」即可常驻右下角后台运行，也可勾选「开机自启」。

### 2. 获取并安装 iPad 客户端（无需 Mac）
本工程使用与 `ManulReader` 相同的 GitHub Actions 云端打包方案：
1. 在 GitHub 新建仓库（建议 Private 私有仓库），将本目录 `PadLink/` 下所有文件推送至仓库根目录。
2. 进入仓库 **Actions** → **Build iPadOS Unsigned IPA (PadLink)** → **Run workflow**（工作流会先执行 `swiftc` 协议自检确保与 Windows 端 HMAC-SHA256 与二进制协议字节一致，再用 `XcodeGen` 编译打包）。
3. 下载 Artifact `PadLink-unsigned-ipa.zip`，解压得到 `PadLink-unsigned.ipa`。
4. 使用 **TrollStore / SideStore / AltStore / 轻松签 / Sideloadly** 签名安装至 iPad。
5. 首次打开请允许 **蓝牙**、**本地网络** 与 **相机** 权限，点击「扫码一键秒连」对准电脑二维码即可完成配对。

### 3. （可选）部署跨网自建中继 `padlink-relay`
将 `dist/padlink-relay-linux-amd64` 上传到任意 Linux VPS：
```bash
chmod +x padlink-relay-linux-amd64
./padlink-relay-linux-amd64 -addr 127.0.0.1:9875 -key "你的可选密钥"
```
前方用 Caddy / Nginx 开启 HTTPS 反代到 `127.0.0.1:9875`（记得放行 WebSocket Upgrade 头），即可在电脑和 iPad 中填写 `wss://relay.你的域名` 实现全网直达。

---

## 本地重新编译与自动化验证

在 Windows PowerShell 中运行：
```powershell
cd "e:\yiqiu\新建文件夹\002app开发\PadLink"
.\build-all.ps1
```
脚本会自动编译 Go 中继（Windows + Linux）、编译 Windows 被控端 `PadLinkHost.exe`、运行 `--self-test`（验证 Win32 `POINTER_PEN_INFO` ABI、HMAC 向量、二维码矩阵、显示器枚举），并运行 `tests/e2e_verify.go`（在 `--dry-run-input` 安全模式下验证 UDP 发现、PIN 错误拦截、HMAC 配对、Token 免密重连、实时桌面 JPEG 推流、全部 7 类二进制输入指令及跨网中继全链路透传，绝不干扰本机真实鼠标与键盘）。

---

## 已知边界与使用提示

- **Windows 蓝牙外设角色**：部分老式 USB 蓝牙适配器不支持 `IsPeripheralRoleSupported`（BLE GATT Server 广播），被控端界面会明确提示原因，不影响 Wi-Fi / 热点 / USB / Tailscale / 中继使用。
- **Windows Ink 原生压感**：需 Windows 10 1809+ / Windows 11；若目标绘图软件不接收合成笔事件，可在数位板顶部一键切换为「绝对鼠标模式」。
- **UAC / 锁屏界面**：Windows 安全机制下普通权限程序无法向管理员权限窗口或 UAC 弹窗注入输入；如需控制此类界面，请右键以管理员身份运行 `PadLinkHost.exe`。
