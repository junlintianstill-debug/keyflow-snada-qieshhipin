# 挂久了切不了歌：原因与修复记录（扩展 2.1.0）

## 现象证据

真实日志 `%LOCALAPPDATA%\KeyFlow\keyflow.log`：

- 2026-12-17 21:50:47～21:56:43：扩展切歌连续成功，期间绑定 `TARGET_TAB_TOKEN bound=tmxr...`。
- 2026-12-17 23:16:50.583：`WEB_EXTENSION_ACTION next ok=False signaled=False detail=`，即后台仍在轮询，却等了 12 秒没有收到目标页应答；随后才由系统媒体会话兜底。
- 2026-12-18 00:03:52～00:04:04：连续五次 `ACTION next result=False ... reason=web-bridge:browser-bridge-not-installed;native:reason=no-session`，整条网页桥都没有轮询。可能是浏览器已关闭，也可能后台/页面被节流，单凭日志无法区分这两种情况。

## 根因

1. **标签身份绑在会变的临时令牌上。** 原生程序持久化的是 `sessionStorage` 里的随机令牌。旧背景脚本只按这个原始令牌记标签页；页面跨站、休眠后恢复或重新建文档时换了令牌，旧条目却仍被当成有效页：缓存着旧标题继续轮询、每约 4 秒重载同一个标签页，原生程序却一直把指令发给已不存在的旧令牌，直到 12 秒超时。
2. **保活依赖页面定时器。** MV3 后台会空闲退出，旧扩展靠音乐页里每 900ms 的 `setTimeout` 供血。页面的定时器在隐藏/休眠/冻结时会被节流或停止；一旦后台睡了，本机 HTTP 请求无法把浏览器里的扩展叫醒。
3. 次要问题：确认回执也放在 `setTimeout(180)` 里，隐藏页会延迟；重连回调共享全局 `port`，旧连接的断开事件可能误伤新连接。

## 修复

- `browser-extension/offscreen.js` + `offscreen.html`：扩展离屏文档每秒向后台发消息，保持后台可响应，与音乐页定时器解耦。
- `browser-extension/background.js`：
  - 顶层 frame 以浏览器标签页为身份发一个 canonical token；同标签页切换 origin 后的新原始 token 记为别名，存 `chrome.storage.local`。iframe 保持独立原始 token，不污染顶层映射；复制标签页单独分配身份。
  - 不再按“心跳旧了”周期性重载。端口断开或指令 2.2 秒没有回执（页面被冻结）时，才在发送指令后重载该标签页；新 content script 连上用稳定身份接住仍在排队的同一条指令。4.5 秒冷却，避免忙时狂刷。
  - 断开的 iframe 条目立即清理；关闭的标签页清掉条目、待办和身份别名。
  - 后台每次启动向标签页发 `keyflow-poke`，不等页面自己的重连定时器。
- `browser-extension/content.js`：执行后立即回执；端口断开只处理自己的连接；收到 poke 立即重连/上报；页面重新可见或 focus 时主动上报。
- `browser-extension/manifest.json`：版本 2.1.0，增加 `storage`、`offscreen` 权限。原生程序与协议无需改动。

## 隔离复现与回归（独立 Edge 152 配置，mock 桥端口 17891，不碰真实配置）

| 场景 | 旧扩展 2.0.2 | 新扩展 2.1.0 |
|---|---|---|
| 正常点击下一首 | 点击 1 次，回执 ok=1 | 点击 1 次，回执 ok=1 |
| 同标签跨 origin（127.0.0.1 → localhost）后向旧令牌发指令 | 旧令牌与已死的第二令牌同时被轮询，缓存标题仍是 First；14 秒内 Second 页面被加载 6 次；向旧令牌发指令 6.5 秒无回执，且仍继续重载 | 只轮询一个 canonical token，标题更新为 Second；Second 仅加载 1 次、无刷新循环；向旧令牌发指令正常回执 ok=1 |
| 清掉 content script 全部定时器模拟心跳被冻结，等 45 秒 | 后台靠重载页面自愈（Second 等场景会多一次加载），旧机制较粗暴 | 后台轮询 45 秒共 282 次不中断；第 45.23 秒发指令仍回执 ok=1，点击 1→2，页面未重载 |
| CDP 把页面置为 `frozen` 等 50 秒后发指令 | 靠周期性重载恢复，会打断页面 | 50 秒共 313 次轮询不中断；指令约 2.30 秒回执 ok=1；页面命中 1→2（仅在需要时重载一次），点击恢复 |
| 「下一首」是跳转链接（推荐视频路径） | — | 仅 1 条回执 ok=1，token 不变，标题更新为 AfterNav，新页点击保持 0，未重复执行 |

测试时从已结束的测试配置读回 `chrome.storage.local`：
`keyflowIdentityV1 {"byRaw":{"tmxt...":"tmxt..."},"byTab":{"1851855072":"tmxt..."}}`，确认别名确实落盘。

## 真实环境验收

- 在 Edge 扩展管理页对已安装的「KeyFlow 网页切歌桥接」点重新加载；页面显示版本 **2.1.0**，检查视图出现 `offscreen.html` 与服务工作进程。仅刷新了目标 B 站标签页，其余标签未动。
- 2026-12-18 21:35:44.691 真实按键切歌日志：
  - `WEB_EXTENSION_ACTION next ok=True signaled=True detail=next-recommendation-first:...李荣浩《戒烟》...`
  - `ACTION next result=True RESULT=True reason=web-extension-tab:next`
- 说明持久化的旧 token 成功匹配到刷新后重新注入的新扩展脚本，仍走网页桥直控，没有退回系统媒体会话，也没有报错。

## 未做

- 没有真的等待数小时挂机；用取消页面定时器 45 秒与冻结页 50 秒做了加速验证（都超过 MV3 的 30 秒空闲线）。
- 未验证浏览器完全退出再恢复后 Chrome 是否保留原标签的 sessionStorage；按 README 说明，彻底重启浏览器后重新拖一次页面即可。
- 未改动或重启正在运行的 `KeyFlow.exe`（原生逻辑未改）；发布包已重新打包。
