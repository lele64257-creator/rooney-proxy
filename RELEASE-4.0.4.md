# Rooney’s Proxy 4.0.4 Pre-release

- 测速内核启用 Mihomo unified-delay，直接显示内核返回的毫秒值，不再取两次独立请求的最小值。使用同一连接上的后续响应减少握手开销影响，不能保证与不同测试地址或设置下的其他客户端数字一致。
- 继续使用 HTTPS generate_204、HTTP 204 校验、本地随机控制端口和临时凭据，测速不修改当前系统代理或 TUN。
- 参考 FlClash 的节点排序交互，新增按延迟排序和恢复订阅顺序；失败和未测节点排后，节点选择身份保持不变。
- 已加载节点通过本机鉴权策略组热切换，保留内核和 TUN。默认保留旧连接，新连接走新节点，可选择关闭旧连接。订阅连接参数变化时会重新加载。
- 切换后核对实际选择，失败时尝试恢复，恢复无法确认时断开。
- 启动先确认 SOCKS5 握手、控制接口及所需 TUN 网卡就绪，再接管系统代理。
- 附带 3x-ui 本机只读升级与 IPv6 网络检查脚本，输出不含客户身份、密码或订阅地址；不会自动运行或修改服务器。

参考：https://wiki.metacubex.one/config/general/
参考：https://github.com/chen08209/FlClash/blob/main/lib/providers/actions/proxies.dart
参考：https://github.com/chen08209/FlClash/blob/main/lib/providers/actions/core.dart

真实依赖的 C# 5 / .NET Framework 4.8 编译、界面交互及十组 Mihomo 配置检查及实际本机热切换检查通过，测试过程中内核 PID 不变。Windows 真实线路、服务器升级状态尚需实测。本次不改变 IPv6 策略、服务器、网站或家宽销售。
