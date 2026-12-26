# Rooney’s Proxy · Windows x64 0.2.0

[下载安装程序](https://github.com/lele64257-creator/rooney-proxy/releases/download/v0.2.0/RooneyProxy-Setup-0.2.0.exe)

通过 HTTPS Clash YAML 导入线路。客户端只读取支持的 VLESS TCP 和 Hysteria 2 节点，不执行订阅脚本。商店、账户流量及付款仍是演示数据。尚未进行 Windows 真机验收，请先在测试环境使用。

## 快速开始

1. 需要 .NET Framework 4.8、[Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 和能访问 GitHub 的网络。安装器未签名，按当前用户安装到 LocalAppData 下的 Programs/RooneyProxy。旧预览版请先退出。
2. 在「节点」中粘贴可信的 HTTPS Clash 订阅地址，导入后选择线路。请勿公开订阅地址。
3. 选择智能分流或全局代理。首次连接从 [Mihomo 官方发布](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36) 下载 1.19.36 独立内核，分别校验 ZIP 和程序的 SHA-256。内核不随安装器分发。
4. 普通模式提供 HTTP/SOCKS 本地代理 127.0.0.1:17890，需在要使用的应用中配置。TUN 模式会修改系统路由和 DNS，需退出后以管理员身份运行客户端。请避免与其他 VPN 同时使用。内核运行状态不代表出口连通或全部流量均被接管。退出前请先断开。
5. 断开时可在「规则」页添加完整域名、域名后缀和关键字规则，策略为直连、代理或拦截。自定义规则优先，之后为常用私有 IPv4 网段、所选 [Perfect-Rules](https://github.com/n0de-sudo/Perfect-Rules) 规则集、.cn 直连，最后走代理。可选规则集由内核从上游 main 分支加载并每日刷新，部分需要 GeoSite 数据。全局模式忽略规则。
6. 「设置」支持开机自启、静默启动、自动检查软件更新和自动更新节点。静默启动时双击托盘图标打开窗口，不自动建立连接。软件启动及每 24 小时检查 GitHub 正式版，有更新时可打开发布页。节点在启动时和每小时刷新，连接中刷新下次生效。

订阅及偏好通过 Windows 当前用户 DPAPI 保存。内核启动时会在 %LOCALAPPDATA%/RooneyProxy/Data 短暂写入包含所选节点的配置，启动完成后删除，异常中止可能留下文件。卸载保留用户数据和内核，如需清除请退出并删除上述 Data 目录。

## 构建

Windows PowerShell 中运行 ./build.ps1，输出 dist/RooneyProxy-Setup-0.2.0.exe。使用 node check.js 测试界面逻辑。直接打开 index.html 仅供浏览器模拟预览。
