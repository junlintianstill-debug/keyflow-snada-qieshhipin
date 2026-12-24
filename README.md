# KeyFlow · 切歌中枢

![GitHub stars](https://img.shields.io/github/stars/junlintianstill-debug/keyflow-snada-qieshhipin?style=social)
![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?logo=windows&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-green)

**摸鱼神器**：把想听的视频网页或音乐软件放在后台，不用切屏幕、不用切窗口，按一下键就能 **上一首 / 下一首 / 暂停继续**。

> Windows 全局切歌插件 · 轻量 · 本地运行 · 不联网 · MIT 开源
>
> 作者说明：本项目的代码、界面与文档由 AI 助手在用户需求下编写与维护，用户负责提出需求与验收。

## 动画演示（纯代码生成）

![KeyFlow 卡通演示动画：小猫上班听歌不用切窗口](docs/demo.gif)

> 如果这个小工具让你上班/上课听歌更顺滑，欢迎点右上角 **Star** 支持一下，让更多需要的人能搜到它。

![KeyFlow 三步上手教程：先绑定按键，再绑定软件或网页，最后点电源开启](docs/tutorial.png)

---

## 30 秒看懂怎么用（新手教程）

口诀：**先绑按键 → 再把软件或网页拖进去 → 最后点电源开启。**

### 第 1 步：绑定按键（左边「输入端」）

左边有三个槽位：**上一首**、**下一首**、**暂停 / 继续**。三个槽位分别设置一次：

1. 用鼠标**点一下**你想设置的槽位（例如点「上一首」）。
2. 槽位边框会亮起，文字变成 **「● 绑定中 · 请按一个键」**。
3. 这时直接**按下键盘上你想绑定的那个键**。例如按 `F9`：键帽会亮起并显示 `F9`，下方出现 **「✓ 绑定成功」**。
4. 再依次点「下一首」「暂停 / 继续」槽位，分别按下你想要的键。

- 支持：字母、数字、方向键、功能键 F1–F24、媒体键、小键盘键，以及 `Ctrl / Alt / Shift / Win + 某个键` 的组合键。
- 三个功能不能共用同一个键，重复时会有红色提示。
- **尽量绑定你不常用的键**，例如 `F9`、`F10`、`Ctrl+Alt+←`、`Ctrl+Alt+→`、小键盘数字键；不要随便绑单独的方向键、字母或空格，以免影响正常打字。

### 第 2 步：绑定软件或网页（右边「输出端」）

绑好按键后，告诉 KeyFlow 要控制**哪一个软件或哪一个网页**：把目标**直接拖到右边「输出端」的大框里**。

**A. 控制桌面音乐软件（比如网易云音乐、QQ 音乐）**

1. 在电脑桌面上找到这个软件的**快捷方式**（图标左下角带小箭头的 `.lnk` 文件）。
2. 或者打开软件的安装目录，找到它的 **`.exe` 程序本体**（例如 `cloudmusic.exe`、`QQMusic.exe`）。
3. 用鼠标按住这个快捷方式或 `.exe` 不放，**拖到 KeyFlow 右边「输出端」的大框里**，然后松开鼠标。
4. 成功后，输出框会显示软件图标、软件名称和当前正在播放的歌名。

> 桌面上没有快捷方式？打开开始菜单搜到软件图标，或进安装目录找到 `.exe`，一样可以拖。Win10/11 开始菜单里的磁贴通常不能直接拖，请用桌面快捷方式或 `.exe`。

**B. 控制浏览器里的视频/音乐网页（比如 B 站）**

1. 先在浏览器里打开你要听的视频网页（例如 B 站视频页）。
2. 用鼠标按住浏览器顶部的**这个标签页**，直接**拖进 KeyFlow 右边「输出端」的大框**里松开；或者把**地址栏左侧的小图标/网址**、或页面里的**链接**拖进去也行。
3. 拖动时 KeyFlow 会自动缩成屏幕右侧的置顶小框，方便你对准；松手后恢复完整面板，并显示「网页音频」、网页标题和当前视频。
4. 之后它只会控制你拖进去的**这一个标签页**，即使这个标签页在后台、你在别的软件里打字，也能切歌。

> **网页切歌必须安装附带的「网页桥接扩展」**（只用装一次，文件已在仓库的 `browser-extension/` 里，安装方法见下方【第 2 步：网页桥接扩展】）。没装时面板会显示「网页桥接未连接」。

**换目标 / 移除目标**：再点一下输出框，它会缩成右侧小框；拖入新目标就会替换。在输出框上点右键可以移除当前目标。

### 第 3 步：点中央圆形电源按钮开启

1. 确认左边键已绑好、右边目标已拖入（并且目标软件/网页已经开始播放）。
2. 点界面**正中间那个大的圆形电源按钮**，状态会从「已关闭」变成 **「开启」**。
3. 开启后，**不管你现在在哪个软件、哪个窗口**，按你绑定的键都会**优先执行 KeyFlow 的切歌/暂停**——视频网页放在后台、最小化都行（别关掉那个标签页）。
4. 面板会显示「正在切换 / 已执行 / 目标未在播放或不支持 / 网页桥接未连接」。

> ⚠️ **不想用时，一定要再点一下中间那个圆形电源按钮关闭**（或退出 KeyFlow）。只要电源开着，你绑定的键在任何界面都会优先触发切歌，而不是那个键原本的功能；关闭后键盘立即恢复原样。

---

## ⚠️ 重要提醒：电源按钮是全局总开关

- KeyFlow 开启后是一个 **全局键盘钩子**。除非你点击界面**中间那个圆形电源按钮把本体关闭**，否则**无论你当前在哪个软件、哪个窗口**，只要按下你已经绑定的键，都会**优先执行 KeyFlow 的切歌 / 暂停功能**，而不是那个键原本的功能。
- 所以**尽量绑定你不常用的键**；不要把常用键随便绑上去。
- 关闭电源或退出 KeyFlow 后，键盘立即恢复原样，不残留后台。

---

## 一键安装 KeyFlow 本体

下载仓库（`Code` → `Download ZIP`）并解压，或者下载 [release/KeyFlow-v1.0.2-win-x64.zip](release/KeyFlow-v1.0.2-win-x64.zip)，然后双击：

```text
一键安装.bat
```

脚本会自动：

1. 把 `KeyFlow.exe`、`media_bridge.ps1` 和网页桥接扩展复制到 `%LOCALAPPDATA%\KeyFlow`（保留已有 `config.ini`）；
2. 创建开始菜单快捷方式，并默认创建一个当前用户登录自启动快捷方式（想跳过可运行 `install.ps1 -NoAutoStart`）；
3. 启动 KeyFlow；
4. 打开浏览器扩展管理页和扩展文件夹，并把扩展路径复制到剪贴板，方便你完成下一步【网页桥接扩展】。

> 本软件不需要管理员权限，**不要「以管理员身份运行」**。Windows 的 UIPI 会阻止普通权限的浏览器把标签页拖进管理员窗口。

---

## 第 2 步（网页切歌必做）：安装网页桥接扩展，只需手动一次

**桥接扩展的源码和全部文件已经给足**，就在仓库的 `browser-extension/` 目录（安装脚本也会复制到 `%LOCALAPPDATA%\KeyFlow\browser-extension`）。浏览器安全策略不允许程序静默安装扩展，所以这一步需要你自己在浏览器里点一下加载：

1. 打开 Edge 的 `edge://extensions/`（Chrome 是 `chrome://extensions/`）；
2. 打开右上角（或左下角）的 **开发者模式**；
3. 点击 **加载解压缩的扩展**（Load unpacked）；
4. 选择文件夹：`%LOCALAPPDATA%\KeyFlow\browser-extension`（路径已由安装脚本复制到剪贴板，文件名输入框直接粘贴即可）；
5. 回到你要控制的视频网页刷新一次。看到扩展「KeyFlow 网页切歌桥接」版本 **2.3.1** 已启用即可。

说明：

- **开发者模式需要保持开启**；如果浏览器升级或重置配置后扩展不再加载，重新执行第 3～4 步即可；
- 扩展是可选组件，但不装它就无法精确控制网页里的切歌按钮（网页会显示「网页桥接未连接」）；
- 扩展只在本地与 `127.0.0.1:17890` 通信，不读取账号、Cookie，不上传任何内容。

---

## 卸载

双击 `一键卸载.bat`（会停止 KeyFlow 并删除本体和快捷方式；浏览器扩展请到扩展管理页手动移除）。

---

## 功能亮点

- **后台切歌，不用切屏**：视频网页放在后台照常播放，按键即可控制，不抢焦点、不切换窗口。
- **任意网页兜底规则**（扩展 2.3.1）：
  - **有播放列表 / 合集时**：下一首、上一首切换到列表相邻项；
  - **没有播放列表时**：`下一首` 点击右侧推荐列表里的**第 1 条非广告视频**（优先匹配 B 站真实结构 `.recommend-list-v1 .video-page-card-small`，自动跳过广告/赞助卡片）；
  - **没有播放列表时**：`上一首` 直接调用浏览器 `history.back()`，**返回上一个页面**（例如从推荐视频回到刚才的歌曲页）；
  - 多个 `<audio>/<video>` 元素时自动在媒体元素间切换；找不到页面按钮时最后才尝试方向键兜底。
- **精确锁定拖入的标签页**：拖入网页目标时立即预绑定该标签页的稳定 token；页面切到推荐视频、标题变化、长时间挂机后仍然只控制这一个标签页，不会误控浏览器里正在播放的其他标签页或网课视频。
- **桥接优先且诚实报错**：拖入的浏览器页面只走网页桥；桥未连接或目标页没响应时直接报 `web-bridge:*`，**不会回退去乱发系统媒体上一首/下一首**。
- **桌面音乐软件也支持**：首选 Windows 系统媒体传输控制（SMTC / GSMTC）；未注册 SMTC 的网易云音乐、QQ 音乐等会回退到其全局快捷键。
- **暂停 / 继续**：网页桥直接对页面 `<audio>/<video>` 调用 `pause()/play()`；没有标准媒体元素时点击常见播放/暂停按钮。
- **单次触发保护**：按下沿触发、按住自动重复全部吞掉、检测物理释放、280 ms 去抖、1.5 秒无事件自动复位；长按不会连续狂切。
- **可拖放、可置顶小框**：点输出框收成屏幕右侧置顶小框，拖桌面快捷方式或浏览器标签页/链接进去；松开自动恢复完整面板。
- **纯本地、体积小**：单个 `.exe`（.NET Framework 4.8，Windows 自带）+ 可选的 MV3 扩展；配置日志都在 `%LOCALAPPDATA%\KeyFlow`。

---

## 适用输出

| 目标 | 怎么拖 / 识别方式 | 说明 |
|---|---|---|
| 网易云音乐、QQ 音乐、酷狗、酷我 | 把桌面快捷方式 `.lnk` 或软件本体 `.exe` 拖进右侧「输出端」 | 首选系统媒体会话；未注册 SMTC 时回退到默认全局快捷键 `Ctrl+Alt+← / Ctrl+Alt+→`，请在软件里不要改掉或关闭全局快捷键 |
| Microsoft Edge / Chrome / Firefox 等浏览器中的视频或音乐网页 | 把浏览器标签页、地址栏网址或页面链接拖进「输出端」 | 任意 http/https 页面；B 站、YouTube 等均可。需要加载附带的 `browser-extension` 网页桥接扩展。网页后台/最小化可切歌，但不要关闭标签页 |
| Spotify、foobar2000 等支持 SMTC 的播放器 | 把快捷方式 / `.exe` 拖进去 | 软件需正在运行、已开始播放并暴露上一首/下一首能力 |
| 其他音乐软件 | 把快捷方式 / `.exe` 拖进去 | 不同版本 App ID 可能不同；检测不到请附 `keyflow.log` 提 Issue |

如果某个网页或软件既不向 Windows 报告媒体会话，也不响应通用音乐快捷键，KeyFlow 无法凭空控制它；面板会明确提示，不会假装成功。

---

## 常见问题

**Q：绑了键以后，为什么我在别的软件里按这个键不灵了/变成切歌了？**
A：因为电源开着时 KeyFlow 的绑定键是全局优先的。这就是反复强调的：**尽量绑不常用的键**；或者点中央电源关闭 KeyFlow。

**Q：拖软件没反应 / 不知道拖什么？**
A：拖桌面上的**软件快捷方式**（`.lnk`），或去安装目录拖 **`.exe`**（不是拖歌曲文件、不是拖文件夹）。拖的时候按住鼠标左键从图标拖到 KeyFlow 右边「输出端」大框再松开。先确保软件里正在播放。

**Q：怎么拖浏览器网页？**
A：在浏览器打开正在播放的视频页，按住顶部的**标签页**拖到 KeyFlow 右侧输出框；或者拖地址栏左侧的网站小图标/网址。拖动时 KeyFlow 会缩成右侧置顶小框，对准松开即可。也可以点击输出框手动缩成小框。

**Q：面板显示「网页桥接未连接」？**
A：Edge/Chrome 没有加载 `browser-extension` 扩展，或浏览器重启后开发者模式被关、扩展被禁用。打开 `edge://extensions/`，开启开发者模式，加载 `%LOCALAPPDATA%\KeyFlow\browser-extension`，再对扩展点一次「重新加载」。扩展 2.3.1 会自动补注入已打开的标签页，不需要刷新正在听的所有页面。

**Q：上一首为什么回到了上一个网页，而不是列表上一首？**
A：这正是没有播放列表时的设计：`上一首` = 浏览器后退到上一个页面；只有页面存在可识别的播放列表/合集时才会切到列表上一项。

**Q：重启后切歌插件不在了？**
A：本版本安装脚本默认创建当前用户登录自启动快捷方式；网页桥接扩展解压安装后会登记在当前浏览器配置中，**开发者模式需保持开启**。如果关闭了开发者模式或换了浏览器配置，需要重新加载扩展文件夹。

**Q：配置文件在哪？**
A：`%LOCALAPPDATA%\KeyFlow\config.ini`；日志 `%LOCALAPPDATA%\KeyFlow\keyflow.log`。删除配置即可恢复默认。

---

## 仓库结构

```text
keyflow-snada-qieshhipin/
├─ AppCore.cs                 输入绑定、低层键盘钩子、单次触发保护、配置
├─ MainForm.cs                Per-Monitor V2 高 DPI 矢量界面、拖放交互
├─ MediaBridge.cs             目标解析、媒体会话桥接
├─ WebBridge.cs               本地回环 HTTP 桥（127.0.0.1:17890）
├─ media_bridge.ps1           调用 Windows GSMTC 的本地脚本
├─ app.manifest               高 DPI 感知声明
├─ build.ps1                  一键编译、打包 CRX 与 Release ZIP
├─ install.ps1 / 一键安装.bat 用户侧一键安装
├─ uninstall.ps1 / 一键卸载.bat
├─ browser-extension/         可选网页桥接扩展（Manifest V3，2.3.1）
│  ├─ manifest.json
│  ├─ background.js           service worker 路由、离屏保活、稳定 tab token
│  ├─ content.js              页面控制：播放列表 / 推荐 / history.back
│  ├─ offscreen.html / offscreen.js
├─ release/KeyFlow-v1.0.2-win-x64.zip  已构建的发布包
├─ docs/                      截图、教程图、修复记录
├─ tests/                     离线回归、真实 B 站页面回归、原生保护测试
└─ .github/workflows/build.yml
```

## 自己构建

Windows PowerShell（需要 .NET Framework 4.x 自带的 `csc.exe`；本机 Chrome 或 Edge 用于把 `browser-extension` 打成签名 CRX）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Version 1.0.2
```

产物在 `dist\KeyFlow-v1.0.2-win-x64.zip`。没有 `browser-extension.pem` 时会生成新密钥并得到新的扩展 ID；这不会影响解压加载使用。

## 测试

```powershell
node tests/regression.mjs      # 隔离无头 Chrome 真实加载扩展 + 双标签页回归
node tests/live-bili.mjs       # 真实 B 站无播放列表页：下一首=推荐第 1 条，上一首=history.back
```

`tests/NativeGuardTests.cs` 可用 `.NET Framework 4.x csc.exe` 与源码一起编译运行，验证未连接网页桥时不会误控别的媒体会话。

## 隐私与边界

- 仅支持 Windows 10 / 11（64 位），不需要管理员权限，不安装驱动，不写系统目录，不改注册表启动项。
- 原生程序只监听 `127.0.0.1:17890` 回环地址；扩展只与该地址通信；不联网、不收集遥测。
- 网页桥接扩展由用户在浏览器里手动加载；所有扩展文件均包含在本仓库。
- 不读取或上传账号、Cookie、聊天记录；只读取媒体标题/播放状态并点击页面自己的切歌/推荐控件。

## License

[MIT](LICENSE)

---

## English

**KeyFlow** is a lightweight, local-only Windows 10/11 global media switcher. Put a video page or music app in the background, bind uncommon keys (e.g. F9/F10/F11), drag a desktop shortcut / `.exe` or a browser tab / URL into the output box, then click the central power button — switch tracks or pause without leaving your current window. The optional Manifest V3 browser bridge (included) adds smart rules for Bilibili-style pages: with no playlist, Next opens the first non-ad recommendation and Previous goes back to the previous page. One-click installer, tutorial images and docs are included. If it helps you, a GitHub Star is appreciated.

---

## 致谢

这是我上传 GitHub 的第一个插件。喜欢我的创意的话，就为我点赞吧～ (｡･ω･｡)ﾉ♡
