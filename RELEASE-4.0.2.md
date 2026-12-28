# Rooney’s Proxy 4.0.2 Pre-release

- 测速成功显示绿色毫秒值，失败显示红色 timeout，悬停可查看错误类别。测速完成不再弹出或保留完成提醒，日志继续记录结果。
- 连接页状态改为「代理中」。
- 商店分区标题独占一行，普通、家宽及流量加购各自分区，修正标题和卡片混排。
- IPv6 说明明确仅控制客户端内核，不限制节点服务器的 IPv6 出口，也不会禁用 Windows 的 IPv6。

延迟通过 Mihomo 的 HTTP delay 接口，经节点请求 HTTPS generate_204 地址，包含代理握手和 HTTPS 请求，不是 ICMP Ping。

C# 5 / .NET Framework 4.8 使用真实依赖编译通过，离线界面交互检查通过。商店布局仍需 Windows 实际缩放比例下复测。本次不修改网站、服务器或家宽销售。

安装包 RooneyProxy-Setup-4.0.2.exe，校验文件 SHA256SUMS-4.0.2.txt。
