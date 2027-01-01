<h1 align="center">FluentFlyout Lyrics</h1>

<p align="center">
  <strong>在 Windows 任务栏上唱卡拉 OK —— 原版 FluentFlyout 的全部功能，加上一套歌词引擎。</strong>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-GPL--3.0-blue"></a>
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-lightgrey">
  <img alt="Upstream" src="https://img.shields.io/badge/upstream-FluentFlyout%202.18.1-informational">
  <img alt="Tests" src="https://github.com/DC1024/FluentFlyout/actions/workflows/verify.yml/badge.svg?branch=master">
</p>

<p align="center">
  <a href="README.md">English</a> | <strong>简体中文</strong> | <a href="README.vi.md">Tiếng Việt</a>
</p>

---

FluentFlyout Lyrics 是 [FluentFlyout](https://github.com/unchihugo/FluentFlyout) 的分支。原版是一个 Fluent 2 风格的 Windows 媒体弹窗工具：音量弹窗、锁定键弹窗、任务栏小组件。

这个分支**保留了原版的全部功能**，在此之上加了一套画在任务栏小组件里的同步歌词引擎——逐字点亮、翻译行、竖排任务栏完整支持；顺带修掉了一批影响日常使用的问题，并把歌词链路纳入了自动化测试。

这是增强，不是重写。上游的改动每月合并一次。

## 相对原版做了什么 🆚

| | 原版 FluentFlyout | FluentFlyout Lyrics |
|---|---|---|
| 音频 / 锁定键 / 即将播放 弹窗 | ✅ | ✅ |
| 任务栏小组件 | ✅ | ✅ |
| **任务栏歌词** | ❌ | ✅ 逐字点亮 · 翻译行 · 竖排 · 每曲偏移 |
| 歌词源 | — | QQ 音乐 · QQ 音乐 V2 · 酷狗 · 网易云 · LRCLIB |
| 开机自启的表现 | 弹出设置窗口 | 静默进托盘 |
| 歌词链路测试 | — | [900 多个自动化用例](https://github.com/DC1024/FluentFlyout/actions/workflows/verify.yml) |

### 1. 任务栏歌词 🎤

这是最大的一块增量。播放时歌词替换掉小组件里的歌名和歌手。

<p align="center">
  <picture>
    <source width="600" media="(prefers-color-scheme: dark)" srcset="docs/images/lyrics-horizontal-dark.png" />
    <source width="600" media="(prefers-color-scheme: light)" srcset="docs/images/lyrics-horizontal-light.png" />
    <img width="600" src="docs/images/lyrics-horizontal-light.png" alt="横排任务栏上的当前歌词行与它下面的翻译">
  </picture>
</p>
<p align="center">
  <picture>
    <source width="120" media="(prefers-color-scheme: dark)" srcset="docs/images/lyrics-vertical-dark.png" />
    <source width="120" media="(prefers-color-scheme: light)" srcset="docs/images/lyrics-vertical-light.png" />
    <img width="120" src="docs/images/lyrics-vertical-light.png" alt="同一段歌词在竖排任务栏上，一行一个字">
  </picture>
</p>
<p align="center">
  <sub>200% 缩放下的渲染结果——上方横排任务栏，下方竖排。歌词由真实控件绘制，任务栏底色由截图探针绘制。</sub>
</p>

- **逐字点亮** — 音源带逐音节时间轴时按卡拉 OK 方式填色；只有行级时间轴时走三级降级的扫描方案
- **翻译行** — 第二行有翻译就显示翻译，没有就显示下一句
- **竖排任务栏** — 歌词一行一个字往下排；一句长过屏幕就沿主轴滚动，而不是在后半个词处截断
- **四个方向各自适配** — 上、下、左、右任务栏分别测绘与排版；左侧任务栏用左右镜像，而不是把整块转 90°
- **每曲偏移** — 按毫秒把歌词提前或延后，按歌曲单独保存
- **自定义颜色与对齐** — 跟随系统主题，或自己填 `#RRGGBB` / `#AARRGGBB` / `#RGB`
- **可与频谱共存** — 两个可以同时开，共用可用宽度
- **制作名单不再进胶囊** — 中文音源会把开片标题卡和整块片尾制作名单当成**带时间轴的歌词行**下发，标题卡要播三十秒，名单里那条中英双语的录音人员还能把整首歌的宽度顶到任务栏上限。现在两者在排版前就被剔掉，胶囊按真歌词宽度走

### 2. 开机不再弹设置窗口

开启自启后，便携版会在媒体服务和窗口初始化成功后更新 Windows 登录项。登录项带有 `--minimized` 参数，重复启动会静默退出。手动再次打开应用仍可唤出设置窗口。

MSIX 版使用 Windows 启动任务。若系统已禁用它，可在「设置 → 应用 → 启动」中检查。

### 3. 修掉的缺陷

- **竖排任务栏一个歌词字都不显示。** 面板宽度从来没被宿主写入。`Canvas` 放在 `Width="Auto"` 的横向 `StackPanel` 里，量出来的排列宽度是 0，于是什么都没排上——而且不会报任何错。
- **竖排长句在后半个词处被截断。** 现在用真实 `TextBlock` 量出折行高度，面板沿主轴撑开。
- **歌词映射库从来没建过表**，每首歌都要先撞一次 `no such table` 才降级。
- **网易云、酷狗的歌词停在第一行不动。** 这些播放器把 Windows 媒体时间轴留在零点；本分支改用本地单调时钟兜底，并用「曲长 ≥ 30 秒」的判据挡掉伪造估计值，避免位置提前回绕。
- **单曲循环时本地时钟卡在曲尾。** 现在会跟着回绕归位。
- **点开歌词设置页直接崩溃。** 对齐卡片里有一个图标名不是真实枚举值，这个问题只在页面构造时抛，编译期完全看不见。
- **歌词面板每换一句就变宽变窄。** 宽度改为按整首最宽的一句算一次，胶囊不再随句子呼吸。
- **拔掉显示器，小组件跑到别的屏幕上。** 目标显示器改用设备路径做身份，不再依赖序号。
- **纯音乐帧会把上一句的内容再画一遍。** 帧应用改成了幂等。

### 4. 性能护栏

- 取帧泵跑在 33 ms，关掉歌词就整个停掉——不留空转的跨进程 COM 调用
- 逐字扫描在时间轴数据不需要昂贵方案时自动降级
- 整窗重排有预算计数器，长句不会每帧触发一次重排
- 歌词和频谱可以共用任务栏，而不是其中一个把另一个静默关掉

### 5. 工程

- **900 多个自动化用例**。歌词引擎不引用 `System.Windows`，所以检索、解析、时间轴与排版计算全都不需要 UI 线程就能断言
- **72 张截图的视觉验收矩阵**，覆盖四个任务栏方向 × 深浅色 × 多种缩放比例
- 一道 CI 门禁：图标名必须是真实存在的枚举值——正是上面那个崩溃的同类问题
- 便携版出包工作流，下载解压即可测试
- [架构文档](docs/lyrics-integration/architecture.md)，写清分层边界与那些「不写下来就一定会踩」的时序规则

## 安装 📥

这个分支提供便携测试包。运行前请安装 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)。项目的改动记录见 [CHANGELOG.md](CHANGELOG.md)。

### 1. 从 GitHub Actions 下载

1. 登录 GitHub，打开[便携版构建工作流](https://github.com/DC1024/FluentFlyout/actions/workflows/build-portable.yml)，选择 `master` 分支上最近一次成功的运行。核对提交号，确认包含你需要的改动。
2. 在运行页面底部的 **Artifacts** 中下载 `FluentFlyoutLyrics-portable-win-x64`。
3. 解压下载的文件。如果里面还有 `FluentFlyoutLyrics-portable-win-x64.zip`，再解压一次。保留整个目录，运行其中的 `FluentFlyoutLyrics.exe`。

ARM64 设备请安装 ARM64 桌面运行时，并选择包含 `FluentFlyoutLyrics-portable-win-arm64` 的成功手动构建。ARM64 版会使用 MicaWPF 内置的 Windows 系统取色回退方案。

测试包保留 30 天。`master` 上只有歌词核心、WPF 应用或便携版工作流的相关路径发生变化时才自动构建，也可手动触发。若没有可用的测试包，或想使用最新提交，请按下节自行编译。

### 2. 自己编译

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 Git 后，在 PowerShell 中执行以下命令。`GitHub Release` 是便携版的本地构建配置。

```powershell
git clone https://github.com/DC1024/FluentFlyout.git
cd FluentFlyout
dotnet publish FluentFlyoutWPF/FluentFlyout.csproj -c "GitHub Release" -r win-x64 --self-contained false -o ./portable
.\portable\FluentFlyoutLyrics.exe
```

### 从原版迁移

设置仍放在 `%APPDATA%\FluentFlyout`。程序沿用原来的单例互斥量，自动导入旧版歌词匹配结果。

但可执行文件名变了，所以要做一次交接：

1. 在托盘菜单里退出原版
2. 删掉旧的 `FluentFlyout.exe`，或者整个旧目录
3. 运行一次 `FluentFlyoutLyrics.exe`——它会把自启项改写成指向自己

不要让两个版本同时跑：它们共用同一个互斥量，后来的那个会直接退出。

在本仓库的版本之间升级则不需要这套交接——设置、歌词缓存和单例标识都放在安装目录之外，把整个目录替换掉就算升级完了。

## 设置项

歌词相关的都在设置页的 **歌词** 里。前提是先打开任务栏小组件。

| 设置项 | 作用 |
|---|---|
| 在任务栏显示歌词 | 总开关。依赖任务栏小组件 |
| 歌词字号 | 单位为像素。任务栏高度不够时自动缩小 |
| 显示翻译行 | 有翻译时第二行显示翻译，没有时显示下一句 |
| 逐字高亮 | 当前句按演唱进度逐字点亮。关掉可降低 CPU 占用 |
| 强制单行 | 只显示当前句，不显示翻译与下一句 |
| 歌词颜色 | 留空跟随系统主题。支持 `#RRGGBB`、`#AARRGGBB` 或 `#RGB` |
| 文本对齐 | 短句在可用宽度内的水平位置。长句需要滚动时一律从左侧开始 |
| 当前歌曲偏移 | 正值让歌词提前，负值延后，单位毫秒。按歌曲单独保存 |
| 歌词源与匹配 | 分别开关各检索渠道，设置最低匹配分与优先采纳分，默认值为 80 和 95 |
| 为当前歌曲选择歌词 | 先点「读取当前歌曲」，可修改歌名、歌手或专辑，再搜索并应用结果。可按歌名和歌手记住选择，也可恢复自动匹配 |

自动匹配会并行检索已启用的渠道，优先级依次为 QQ 音乐、QQ 音乐 V2、酷狗、网易云、LRCLIB。首选渠道达到优先采纳分时可直接采用。设置从下一次检索起生效。

最终匹配结果和手动选择保存在 `%APPDATA%\FluentFlyout\Lyrics\lyrics-cache-v2.db`。首次使用时从 `%APPDATA%\TaskbarLyrics\database` 导入兼容的旧版 JSON 结果，保留原文件。

从 `user-lyric-bindings-v1.json` 导入的手动选择适用于不同的歌词源设置。「清除手动选择并自动匹配」只清除当前歌名和歌手对应的手动选择，保留其他歌曲及自动缓存。升级已有数据库时，程序只会迁移与原始 V1 文件中的记录信息、歌词内容都一致的旧条目。

在 **任务栏小组件** 中可选择边缘进度条、封面进度环或关闭进度显示。**锁定键** 页面可单独设置浮窗位置。媒体键或音量键与其他程序冲突时，可在 **高级** 中关闭键盘钩子触发浮窗。

滚轮调节音量时，可选择系统主音量或当前播放器。选择播放器后，如果找不到它的音频会话，这次滚动不会改变系统主音量。

切换到波斯语、阿拉伯语或希伯来语时，界面会从右向左排列。缺少翻译的文字显示英文。导入设置时，如果保存的语言已不受支持，应用会跟随系统语言，保留其余设置。

> **不向系统报告播放进度的播放器。** 网易云、酷狗等把 Windows 媒体时间轴留在零点——进度一直是 `00:00`，从不前进。本分支会识别这种情况，改为从本次播放的起点计时，歌词照样滚动。从中间续播或拖动进度条后，计时会差出你跳过的那段，用「当前歌曲偏移」校正。

## 与上游的关系

- 原版应用来自 [unchihugo/FluentFlyout](https://github.com/unchihugo/FluentFlyout)。
- 歌词引擎按需移植 [ANYNC/TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) 的 Core 和测试。两个上游的具体提交见[同步记录](docs/lyrics-integration/upstream-sync.md)。
- 上游改动**每月合并一次**，用 merge commit 而不是 squash——squash 会让上游提交在祖先关系里消失，下次合并的基点就错了，同一段 diff 会被反复重放。
- 本分支自己的改动叠在上面。同步时若冲突，宁可中断交人工处理，也不静默丢弃。

## 已知差异

- 界面只有**英文与简体中文**两个词典更新了产品名。荷兰语的 `FluentFlyout's`、土耳其语的 `FluentFlyout'un` / `FluentFlyout'tan` 带属格与后缀元音和谐，机器替换会生成语法错误的假文案；其余 27 种语言由上游在 Weblate 上维护，在这里改只会在每月同步时制造冲突。这是取舍，不是遗漏。
- 根命名空间仍是 `FluentFlyoutWPF`。那是纯内部标识，改它要动 127 个文件，用户一个字符也看不见。
- MSIX 打包路径有定义但从未跑通过：本仓库没有 Store 签名证书。

## 致谢 🙌

- [Hugo Li](https://unchihugo.github.io) — FluentFlyout 原作者、Microsoft Store 发布者、中文与荷兰语翻译
- [ANYNC](https://github.com/ANYNC/TaskbarLyrics) — TaskbarLyrics 作者，歌词引擎的 Core 层移植自该项目
- [LiAuTraver](https://github.com/LiAuTraver)、[AksharDP](https://github.com/AksharDP)、[nopeless](https://github.com/nopeless) — 上游代码贡献者
- [Hykerisme](https://github.com/Hykerisme) — 上游中文翻译

## 许可

GPL-3.0-or-later，继承自 FluentFlyout，见 [LICENSE](LICENSE)。移植自 TaskbarLyrics 的 Core 层保留其 MIT 声明，见 [LICENSE-TaskbarLyrics](LICENSE-TaskbarLyrics)。第三方组件列在 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

### 依赖

- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
- [Dubya.WindowsMediaController](https://github.com/DubyaDude/WindowsMediaController)
- [MicaWPF](https://github.com/Simnico99/MicaWPF)
- [Microsoft.Toolkit.Uwp.Notifications](https://github.com/CommunityToolkit/WindowsCommunityToolkit)
- [NAudio](https://github.com/naudio/NAudio)
- [NLog](https://nlog-project.org/)
- [unchihugo.WPF-UI](https://github.com/unchihugo/wpfui)
- [WPF-UI-Tray](https://github.com/lepoco/wpfui)
