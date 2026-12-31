# Rooney's Proxy — Rust + Slint

以 4.9.0 为功能基线的独立 Windows 客户端重写。全部应用界面由 Slint 本地绘制；不使用 WebView、Tauri、WinForms 或网站 HTML 作为应用界面。只有登录授权会打开系统默认浏览器，继续使用现有网站登录及 Turnstile。客户端通过一次性、PKCE 绑定的授权接收会话，不接收或保存密码。

## 4.9.0 界面还原

`4.9.0-rust.2` 依据原 `index.html` 与原生商店的布局参数，还原黑白侧栏、图标导航、点阵连接面板、节点卡片、分组套餐卡片、账号流量卡片、规则和设置分区。控件由本地 Slint 绘制，应用不嵌入 HTML 或 WebView。现有浏览器登录授权、Mihomo、会话与缓存逻辑继续沿用。内置 Noto Sans SC 中文字体，避免英文 Windows 缺少中文字体时漏字；字体许可证随安装包提供。

调试构建可执行 `--preview OUTPUT_DIR WIDTH HEIGHT`，使用软件渲染器生成浅色、深色及弹窗等 21 个界面状态的截图。此模式仅含虚构数据，不创建账号、网络请求或系统代理设置，发行构建不包含它。

## 功能与边界

- 本地连接、节点、商店、订单、账号、规则、设置、日志七个页面；商店和收款码直接读取 JSON API 和图片数据。
- 会话、节点缓存和偏好在 Windows 使用当前用户 DPAPI 加密保存。退出登录清除会话与节点。完整验证后可离线连接 24 小时；过期断开，每五分钟重试验证，只在原流量池恢复，不混用月套餐和不计时。
- Windows x64 构建静态链接 VC 运行库，并检查实际 EXE 导入表，拒绝需要额外 VC 或 WebView DLL 的安装包。继续使用 Mihomo 1.19.36，安装包内含校验过的官方内核 ZIP、对应源码和 GPL 许可证。连接不需要再联网下载内核。
- 连接、模式和节点切换遵循 4.9.0 的停止/启动与失败恢复逻辑，不包含已撤回的 4.0.4 策略组热切换。TUN 仍需用户以管理员身份运行。
- 系统代理保存原设置，通过独立守护进程在客户端异常结束后尝试恢复；其他应用接管的代理不会被覆盖。Mihomo 绑定 Windows Job Object，在客户端结束时退出。
- 统一延迟由独立内核测量，不修改当前系统代理/TUN。成功绿色，失败红色 timeout。当前原生实现串行逐个测速，可取消；网络请求有超时，取消不等于立即终止已经发出的网络请求。
- 开机自启、静默启动、托盘连接/TUN/退出、匿名检查更新、认证下载、SHA-256 校验、安装目录/桌面快捷方式/安装后打开。
- 原生更新使用独立 `/api/client/native-version` 与 `/api/client/native-download` 频道，不会把旧 C# 安装包误认为 Rust 更新。该频道尚未部署安装包时明确返回“尚未发布”。

## 构建

Windows 安装 Rust stable、Python 3 与 NSIS，执行 `native/build.ps1`。它运行 Rust 测试、编译 Slint 界面、校验并打包离线内核，然后生成 `dist/RooneyProxyNative-Setup-4.9.0-rust.2.exe`。

本机开发可运行 `cargo test --manifest-path native/Cargo.toml` 与 `cargo run --manifest-path native/Cargo.toml`。非 Windows 平台仅用于界面和逻辑测试，不会修改系统代理或启动 Windows 内核。正式 Windows 构建由 `.github/workflows/native-windows.yml` 验证；构建通过不代表真实节点、TUN 与系统恢复已完成实机验收。

## 配套服务器接口

`server/rooney_native.py` 仅增加浏览器授权和原生更新接口。现有登录、人机验证、订单、价格、额度、家宽配置均沿用原机制。浏览器授权使用共享的专用 SQLite 文件，不改变两站业务表结构；授权成功时创建正常的会员会话。两站可以使用不同或动态系统账号：部署脚本仅给两个服务添加专用附加组，并在独立授权目录设置访问及默认 ACL，保留原 User、DynamicUser 与 UMask。授权页面明确展示账号和核对代码，必须登录并主动确认。

先运行 `python3 -B native/server/test_native_auth.py` 做隔离测试。部署包中的 `deploy.py --check` 检查两个站点版本与原家宽状态，`--execute` 备份并安装代码、重启站点后复查，失败仅回滚代码，不恢复旧业务数据库。服务器补丁需要单独执行，客户端不会自行修改服务器。

## 许可证

项目自有源代码采用 MIT。安装包附带 `THIRD-PARTY-NOTICES.txt`，保留锁定依赖的许可证与版权声明；修改 Cargo.lock 后需重新生成，并由构建脚本核对。Slint 按其 Royalty-free Desktop, Mobile, and Web Applications License 2.0 使用，原文见 `assets/Slint-LICENSE.md`；设置页包含官方 AboutSlint 署名组件。发布原生安装包的公开页面须保留下方官方署名标识。Mihomo 的 GPL 许可证和对应源码随安装包提供。

[![Made with Slint](https://raw.githubusercontent.com/slint-ui/slint/master/logo/MadeWithSlint-logo-whitebg.png)](https://slint.dev)

本分支不会替换 4.9.0 正式版，也不会自动部署服务器或打开网站客户端下载入口。
