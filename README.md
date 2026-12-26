# Rooney's Proxy

**0.1.0 · Windows x64 离线界面预览**

本版用于体验界面。所有节点、延迟、价格、流量和订单均为示例，未接入代理内核、网站账号或支付系统。连接开关不会改动电脑网络，关闭后清空模拟订单。

## 运行

在 [Releases](https://github.com/lele64257-creator/rooney-proxy/releases) 下载 RooneyProxy-Windows-x64.zip，完整解压后打开 RooneyProxy.exe。需要 .NET Framework 4.8 与 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。预览程序尚未签名。

也可以直接在现代浏览器打开本仓库的 index.html，界面与 Windows 程序共用。

## 试用

1. 在「节点」选择普通或家宽线路，回到「连接」演示分流模式与连接状态。
2. 在「商店」选择套餐，切换微信或支付宝，确认模拟付款。
3. 在「我的」查看模拟订单。左下角可切换深浅主题。

## 本地构建

在 Windows x64 上使用 PowerShell 运行 ./build.ps1。脚本从 NuGet 获取固定版本的 WebView2 SDK，调用 .NET Framework C# 编译器生成程序，输出到 dist。WebView2 的许可及声明随安装包提供。
