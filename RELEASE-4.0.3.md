# Rooney’s Proxy 4.0.3 Pre-release

- 参考 v2rayN 真连接延迟的采样思路，同一 HTTPS 地址采样两次，间隔 100 ms，取有效结果中较小值；不使用 TCP Ping 冒充真延迟，不保证数值必然降低。
- 继续使用独立 Mihomo 测速进程，不切换当前节点、系统代理或 TUN。
- 测试地址必须返回 HTTP 204，异常网页不计为连接成功。
- 停止测速会中止等待中的控制请求，取消后不再写回迟到结果。
- 成功绿色、失败红色 timeout，不显示完成提醒。

实现参考而非复制源码。v2rayN 当前使用 HttpClient 测量，本客户端保持 Mihomo delay 接口，结果不能视为两者严格一致。

参考：https://github.com/2dust/v2rayN/blob/master/v2rayN/ServiceLib/Handler/ConnectionHandler.cs

C# 5 / .NET Framework 4.8 真实依赖编译与离线界面检查通过。仍需 Windows 实际线路复测。本次不修改 IPv6 开关行为、服务器、网站或家宽销售。
