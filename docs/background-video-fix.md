# 当前网页在放视频时切不了绑定页面：根因与修复（v1.0.1 / 扩展 2.2.0）

## 现场证据

- `config.ini`：`enabled=1`，`prev_vk=37`（←）、`next_vk=39`（→），目标为拖入的 B 站标签页，`target_tab_token` 为空。
- `keyflow.log` 2026-12-23 15:38:08 / 15:38:12：初始 `ACTION next/prev result=True reason=native-title-match`，说明键盘低层钩子和动作队列正常。
- 15:38:55、15:39:00、15:39:02、15:39:05 连续四次：`ACTION next result=False ... reason=web-bridge:browser-bridge-not-installed;native:reason=next-disabled`。按键已经捕获并执行，不是“右键没响应”。
- 后台只读 UIA 快照：前台是智慧树的课程视频（正在播放），后台另有一个 B 站标签页也在播放；`media_bridge.ps1 -Action list` 只列出一个 `MSEdge` SMTC 会话。Windows 把同一浏览器的标签页聚合成一个 App ID，系统媒体会话无法指出是哪个标签页。
- Edge `Default\Secure Preferences` 当前没有 KeyFlow 扩展注册；但 `127.0.0.1:17890` 原生监听存在，KeyFlow PID 17372。浏览器于 2026-12-19 20:59:41 重启后，开发者模式侧载的网页桥没有被加载，所以所有网页目标退回了不可定向的系统媒体会话。

## 两个叠加缺陷

1. **运行环境：网页桥接扩展没运行。** 对“拖入的指定标签页”做定向控制必须由 `browser-extension` 在该标签页内执行；SMTC 只能操作浏览器当前暴露的那一个会话。当另一个前台页面在放视频并占用会话时，原生兜底会得到 `next-disabled`，无法切到后台绑定的 B 站页。
2. **原生逻辑：`TargetNativeCapable` 一旦置真就永久免校验。** 旧 `MediaBridge.cs` 在之后的原生调用中既不传 `-ExpectedTitle`，C# 里也以 `TargetNativeCapable || TitlesLikelySame(...)` 放行，`MainForm.UpdateMedia` 同样优先信任该标志。于是第一次原生成功后，即使 Edge 的单一 SMTC 会话已换成别的视频，也仍可能向错误页面发送动作并显示匹配成功。这解释了“第一次能切，后来换了当前网页就开始失败/乱跳”。

## 修复

- `MediaBridge.SendAction` / `SendToggle`：只要目标是拖入的浏览器页面，每次都把保存的页面标题交给 `media_bridge.ps1 -ExpectedTitle`，并只在实时标题匹配时接受原生结果；不匹配时返回 `unbound-media-session`，绝不向另一页发送。`TargetNativeCapable` 只保留作上次探测命中的诊断提示，不再有放行权力。
- `MainForm.UpdateMedia` / `OnActionResult`：移除对旧标志的信任；实时标题不匹配且网页桥未连接时显示「网页桥接未连接」，并提示在 `edge://extensions` 重载 KeyFlow 网页切歌桥接。
- `browser-extension` 2.2.0：新增 `scripting` 权限，服务工作线程启动时向已打开的 http/https 标签页补注入 `content.js`；`content.js` 加 `window.__keyflowContentV22` 防重复注入。这样重载扩展后不用刷新、不用切走用户当前页面。
- `WebBridge` 新增只读 `/status`（仅回环），用于确认扩展轮询年龄与最近标题；`KEYFLOW_BRIDGE_PORT` / `KEYFLOW_DATA_DIR` 仅作隔离回归入口，正常安装仍用 17890 与原配置目录。

## 后台回归（不碰用户前台）

- `tests/regression.mjs`：隔离临时 Chrome 137 无头配置，真实加载扩展 2.2.0，两个本地 mock 标签页。目标页 `visibilityState=hidden`、干扰页 `visible` 且正在播放；按标题派发 1 次后目标页点击计数 1、干扰页 0；目标页改标题后，用稳定 tab token 再派发一次，目标页计数 2、干扰页仍 0，两次扩展回执均为 `next-control:下一首`。
- `tests/NativeGuardTests.cs`：构造旧版本会被污染的持久状态 `TargetNativeCapable=true` + 不匹配的哨兵标题，调用真实 `MediaBridge.SendAction` / `SendToggle`；修复后两者均返回 false，日志为 `web-bridge:browser-bridge-not-installed;native:reason=no-session`，没有向当前 Edge 媒体会话发送任何动作；标题匹配正例/反例通过。

## 仍需环境动作

运行中的 Edge 没有加载 KeyFlow 扩展，原生进程无法把未签名侧载扩展注入正在运行的浏览器。本次不抢前台、不重启浏览器；在后台恢复扩展加载前，原生端只会诚实拒绝错误会话，不会乱控当前课程视频。若 Edge 再次禁用开发者模式扩展，需要在扩展页重新加载一次；扩展 2.2.0 会自动接管已打开的标签页。

## 2026-12-24 实际补齐（v1.0.2 / 扩展 2.3.1）

- 已在当前 Edge `Default` 配置的 `edge://extensions/` 实际点击「加载解压缩的扩展」，选择 `%LOCALAPPDATA%\KeyFlow\browser-extension`；Edge `Secure Preferences` 已登记该扩展路径，且 `developer_mode=true`。此前只改了源码和 zip、没有真正把桥装进浏览器，这是「网页桥接未连接」的直接原因。
- 修正目标标签页绑定：拖入网页时立即用标题在当前扩展 tab 快照中预绑定稳定 `target_tab_token`；页面跳到推荐视频后标题变化也仍指向同一标签页。原先 token 为空且配置标题过期（`《生日快乐》司凤版`，实际标签已变为 `[司凤电台] ...`），导致首按无法命中。
- `MediaBridge` 对拖入的浏览器页面**只**交给网页桥：桥未连接/未响应时返回 `web-bridge:*`，不再回退到全浏览器共享的 SMTC 上一首/下一首，避免不符合「无播放列表：下一首=推荐第 1 条，上一首=history.back()」。
- `content.js` 推荐选择器优先匹配 B 站真实 DOM `.recommend-list-v1 .video-page-card-small a[href*="/video/"]`，并跳过广告卡片。
- 真实按键验收（Edge 原窗口目标标签页 `tmy0dl1uj5abm48ui`）：
  - `WEB_EXTENSION_ACTION next ok=True detail=next-recommendation-first:... -> /video/BV1ExpA6aE3U/?...recommend_more_video.0`
  - `WEB_EXTENSION_ACTION prev ok=True detail=history-back`，URL 回到 `https://www.bilibili.com/video/BV1uGxz6ZEK3/?spm_id_from=333.788.player.switch&vd_source=...`
  - `/status` 返回 `extensionAlive=true, extensionVersion=2.3.1`；离线回归与真实 B 站无播放列表页回归均通过。
