# Rooney’s Proxy · Windows x64 0.3.8

[下载安装程序](https://github.com/lele64257-creator/rooney-proxy/releases/download/v0.3.8/RooneyProxy-Setup-0.3.8.exe)

登录后自动识别账号归属并读取订阅。主窗口内的购买和订单页使用真实结账页，付款前请核对金额。未进行 Windows 真机验收，请先在测试环境试用。

## 快速开始

1. 需要 .NET Framework 4.8、[Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。首次在线下载内核和更新外部分流规则仍需访问 GitHub。安装器未签名，可浏览或输入可写的本地安装目录。可分别选择创建桌面快捷方式和安装完成后启动。升级前退出托盘程序，默认沿用旧目录。更换位置会保留旧文件。
2. 登录账号后选择线路。购买后点击「返回客户端」可刷新订阅。登录会话保存在当前 Windows 用户的 WebView2 配置中，不保存密码。配套网站升级后，电脑端新登录最多保持 90 天，正常使用会自动续期。退出、修改密码或会话失效后需要重新登录。
3. 选择智能分流或全局代理。首次连接从 [Mihomo 官方发布](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36) 下载 1.19.36 独立内核，分别校验 ZIP 和程序的 SHA-256。内核不随安装器分发。无法访问 GitHub 时可将原始 mihomo-windows-amd64-compatible-v1.19.36.zip 放到 %LOCALAPPDATA%/RooneyProxy/Data 下，保留原文件名，下次连接时会校验并使用。
4. 普通模式提供 HTTP/SOCKS 本地代理 127.0.0.1:17890，可在断开时修改混合端口，需在要使用的应用中配置。TUN 模式会修改系统路由和 DNS，需退出后以管理员身份运行客户端。请避免与其他 VPN 同时使用。内核运行状态不代表出口连通或全部流量均被接管。退出前请先断开。
5. 断开时可在「规则」页添加完整域名、域名后缀和关键字规则，策略为直连、代理或拦截。自定义规则优先，之后为常用私有 IPv4 网段、所选 [Perfect-Rules](https://github.com/n0de-sudo/Perfect-Rules) 规则集、.cn 直连，最后走代理。可选规则集由内核从上游 main 分支加载并每日刷新，部分需要 GeoSite 数据。全局模式忽略规则。
6. 「设置」支持开机自启、静默启动、自动检查软件更新和自动更新节点。静默启动时双击托盘图标打开窗口，不自动建立连接。每次启动检查一次网站版本，无需登录。下载仍需登录。在「设置」点击「检查更新」，确认后直接下载。服务器负责校验 GitHub SHA-256，客户端核对文件大小、程序集名称和版本。安装包未签名，请核对来源。节点在启动时和每 24 小时刷新，连接中刷新下次生效。

站点标识及偏好通过 Windows 当前用户 DPAPI 保存。内核启动时会在 %LOCALAPPDATA%/RooneyProxy/Data 短暂写入包含所选节点的配置，启动完成后删除，异常中止可能留下文件。卸载保留用户数据和内核，如需清除请退出并删除上述 Data 目录。

## 构建

Windows PowerShell 中运行 ./build.ps1，输出 dist/RooneyProxy-Setup-0.3.8.exe。使用 node check.js 测试界面逻辑。直接打开 index.html 仅供浏览器模拟预览。
