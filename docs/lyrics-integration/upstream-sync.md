# 上游同步手册

两个仓库都是 fork，会持续收到上游更新。本文规定**什么时候同步、怎么同步、冲突怎么处理**。

[移植基线](baseline.md) 保留首次移植时的提交和回归数字。下次同步请从下表中的提交开始比较。

### 2026-12-30 同步记录

| 上游 | 本次对齐提交 | 集成范围 |
|---|---|---|
| [unchihugo/FluentFlyout](https://github.com/unchihugo/FluentFlyout) 的 `master` | [`380e37f`](https://github.com/unchihugo/FluentFlyout/commit/380e37f66992bcd24946e0d6b51962c61ebd116d) | 每 500 ms 检查宿主和已完成的 UIA 查询，空闲时仍每 1.5 秒完整定位。合入多语言更新，波斯语使用从右向左排版。保留本地中文进度模式、键盘设置、品牌和版本配置。 |
| [ANYNC/TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) 的 `main` | [`d87a08d`](https://github.com/ANYNC/TaskbarLyrics/commit/d87a08de5818379cf2cfed434192c8831cafbb3e) | 移植原曲校验和测试。手动匹配在切歌或切换播放器时取消请求、清除过期候选，应用与保存分别提示。按本地固定顺序说明网易云逐字时间缺失时的可选歌词源。 |

### 2026-12-29 同步记录

| 上游 | 本次对齐提交 | 集成范围 |
|---|---|---|
| [unchihugo/FluentFlyout](https://github.com/unchihugo/FluentFlyout) 的 `master` | [`7beb62b`](https://github.com/unchihugo/FluentFlyout/commit/7beb62be280f1d85e2565504128d1cb760453e8e) | 合入 2.18.1.0 及后续提交，保留 DC1024 的歌词、恢复逻辑、品牌及发布配置 |
| [ANYNC/TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) 的 `main` | [`089ae45`](https://github.com/ANYNC/TaskbarLyrics/commit/089ae455cff5506f4a252637dafb21860e617b14) | 移植适用的 Core 和测试，在 WPF 中接入歌词源、分数、手动匹配与独立 SQLite 缓存 |

[PR #35](https://github.com/DC1024/FluentFlyout/pull/35) 保留 FluentFlyout 的提交历史。TaskbarLyrics 的独立应用、播放器专用插件和安装程序不进入本项目。官方曲目 ID 接口需要调用方提供标识，当前 WPF 仍用 SMTC。

---

## 1. 三仓库拓扑

```
unchihugo/FluentFlyout  ──fork──>  DC1024/FluentFlyout  ──>  本地 forks/FluentFlyout
        (上游)                          (我们的主战场)              master + feat/*

ANYNC/TaskbarLyrics     ──fork──>  DC1024/TaskbarLyrics ──>  本地 forks/TaskbarLyrics
        (上游)                     (只读参考，不提交)           （只在对比实现时 fetch）
```

本地两个 clone 都配了 `upstream` 远端，但 **push URL 被设为 `DISABLED`**：

```bash
git remote -v
# upstream  https://github.com/unchihugo/FluentFlyout.git (fetch)
# upstream  DISABLED (push)
```

这是故意的。`git push upstream` 会直接报错，而不是尝试推送到别人的仓库。
**不要**为了"方便"把它改回来。

---

## 2. 分支模型

| 分支 | 用途 | 保护 |
|---|---|---|
| `master` | 与上游对齐的主线，只接受 PR 合并 | ruleset `protect-master`，要求 J1 + J2(win-x64) 通过 |
| `feat/*` | 单个功能或阶段 | 无 |
| `refactor/*` | 纯重构，不改行为 | 无 |

`master` 的 ruleset 还会阻止删除和 force-push。**不要绕过它**——如果某个改动必须直推，
说明分支模型用错了，应该开 PR。

---

## 3. 同步上游的时机

不是越勤越好。三个明确的触发点：

| 触发点 | 动作 |
|---|---|
| 准备开一个新的功能分支前 | `git fetch upstream` 看一眼，有更新就合到 `master` |
| 上游发了新版本 tag | 必同步，并跑一遍 326 回归 |
| 上游改动了媒体会话 / 任务栏相关代码 | 必同步，因为 P2 渲染层要接这些接口 |

日常开发中途**不要**随手 merge upstream。半合不合的状态会让 CI 失败原因难以归因。

---

## 4. 同步 FluentFlyout

```bash
cd forks/FluentFlyout

git fetch origin master
git fetch upstream master
git switch -c "chore/sync-upstream-$(date +%Y%m%d)" origin/master
git log --oneline HEAD..upstream/master
git diff --stat HEAD...upstream/master
git merge --no-ff upstream/master

# 解决冲突并完成合并后，在 Windows 上验证
dotnet build FluentFlyout.Lyrics/FluentFlyout.Lyrics.csproj -c Release -warnaserror
dotnet test FluentFlyout.Lyrics.Tests/FluentFlyout.Lyrics.Tests.csproj -c Release

# 只推送到 DC1024 的同步分支
git push -u origin HEAD
```

向 `DC1024/FluentFlyout` 的 `master` 提交 PR，等必需检查通过后选择 **Create a merge commit**，
让下次同步能直接找到共同祖先。保持分支保护开启。

---

## 5. 同步 TaskbarLyrics

这个仓库**只读**。我们不再向它提交，也不需要合并它的更新。

只在需要对比 Core 实现时 fetch：

```bash
cd forks/TaskbarLyrics
git fetch upstream main
base=d87a08de5818379cf2cfed434192c8831cafbb3e
git log --oneline "$base"..upstream/main
git diff "$base"..upstream/main -- TaskbarLyrics.Core/ TaskbarLyrics.Core.Tests/
```

如果上游修了 Core 层的 bug，需要**手工**把那个修复搬到 FluentFlyout 侧
（`FluentFlyout.Lyrics/` 对应文件），并补一个测试。不要尝试 merge——两边的目录结构、
命名空间、TFM 都已经不同，merge 只会产生一堆无意义冲突。

### 搬运上游修复的检查清单

- [ ] 找到对应的 FluentFlyout 侧文件（命名空间已从 `TaskbarLyrics.Core.*` 改为 `FluentFlyout.Lyrics.*`）
- [ ] 保留文件头部的 SPDX 出处说明
- [ ] 补一个能复现该 bug 的测试（如果上游没带测试）
- [ ] `-warnaserror` 下 0 警告
- [ ] 现有回归用例和新增测试通过，更新同步记录及下次比较的基线

---

## 6. 冲突处理

### 6.1 预期会冲突的地方

| 位置 | 为什么会冲突 |
|---|---|
| `FluentFlyout.sln` | 上游增删项目时会重排配置块，我们这边也有改动 |
| `.github/workflows/*.yml` | 上游会调 action 版本，我们加了 `verify.yml` |
| `FluentFlyoutWPF/` 下的文件 | P2 之后我们会往主工程里加代码 |
| `README.md` | 上游常改 |

### 6.2 处理原则

1. **`FluentFlyout.sln` 冲突不要手工解**。正确做法是：
   ```bash
   git checkout --theirs FluentFlyout.sln    # 先取上游版本
   dotnet sln FluentFlyout.sln add FluentFlyout.Lyrics/FluentFlyout.Lyrics.csproj
   dotnet sln FluentFlyout.sln add FluentFlyout.Lyrics.Tests/FluentFlyout.Lyrics.Tests.csproj
   dotnet sln FluentFlyout.sln add FluentFlyout.Lyrics.Probe/verify.csproj
   ```
   让工具重建，比手工对齐 GUID 可靠得多。

2. **`verify.yml` 冲突时保留我们的版本**，但检查上游是否升级了 action 版本
   （`checkout@vN`、`setup-dotnet@vN`），有就跟着升。

3. **`FluentFlyoutWPF/` 的冲突**：这部分是 P2 之后的主要风险区。原则是
   **上游优先**——我们的歌词代码应该尽量集中在独立文件里，减少对上游文件的侵入式修改。
   如果发现某个改动必须动上游的核心文件，先想想能不能用 partial class 或事件订阅绕开。

---

## 7. 权限与凭据

| 项 | 要求 |
|---|---|
| PAT scope | `repo` + **`workflow`**（改 `.github/workflows/` 必须有 workflow scope，否则推送被拒） |
| 仓库可见性 | **public**。私有仓库的 Windows runner 按 2× 分钟计费 |
| Actions | fork 上需要**手动**在 Actions 页面点一次启用 |

### 本机的一个坑

`~/.git-credentials` 里有 PAT，但 **WorkBuddy 自带的 PortableGit 没有 `git-credential-store.exe`**：

```bash
ls /mingw64/bin/git-credential*
# git-credential-helper-selector.exe
# git-credential-manager.exe
# git-credential-wincred.exe
# —— 没有 store
```

所以 `git config credential.helper store` 是个空指令，`git push` 会报
`could not read Username for 'https://github.com'`。

**绕过方式**（不要改全局配置）：

```bash
TOKEN=$(sed -n '1p' ~/.git-credentials | sed 's|https://[^:]*:\([^@]*\)@.*|\1|')
git -c credential.helper= push "https://x-access-token:${TOKEN}@github.com/DC1024/FluentFlyout.git" <branch>
```

### 代理的坑

环境变量里的 `https_proxy=http://127.0.0.1:3321` 指向的是 **WorkBuddy 自己的
`sandbox-cli.exe`，不是代理**。真正的代理在 **7897**（`verge-mihomo.exe`）。

```bash
# 确认哪个端口是真的代理
netstat -ano | grep LISTENING | grep -E ':(3321|7897)'
# 逐个试
curl -s -o /dev/null -w '%{http_code}\n' -m 8 -x http://127.0.0.1:7897 https://github.com
```

推送时显式指定：

```bash
https_proxy=http://127.0.0.1:7897 git -c http.version=HTTP/1.1 push ...
```

---

## 8. CI 分层

| 层级 | 触发 | 内容 | 耗时 |
|---|---|---|---|
| L1 | 每个 PR | J1 探针、J2 x64 编译、J3 单测、J4 视觉验收、dotnet-format | ~3 min |
| L2 | 推送到 master 且匹配 `verify.yml` 的路径 | J1 至 J4，J2 同时编译 x64 和 ARM64 | ~3 min |
| L3 | 手动运行 `verify` | J1 至 J4，`run_arm64` 默认勾选，取消后 J2 只编译 x64 | ~3 min |

主分支保护规则要求 `J1 兼容性探针` 和 `J2 Core 编译 (win-x64)`。
`run_arm64` 只控制 Core 编译矩阵。需要 ARM64 便携包时，单独在 `build-portable` 中勾选 `upload_arm64`。

---

## 9. 常见故障速查

| 症状 | 原因 | 处理 |
|---|---|---|
| `CONNECT tunnel failed, response 502` | 代理端口选错或代理抖动 | 按 §7 确认 7897，重试 |
| `could not read Username` | `credential.helper store` 无效 | 按 §7 用内联 token |
| `GH006: Protected branch update failed` | 直推 master | 开 PR |
| `No .NET SDKs were found` | `dotnet` 指向只有运行时的目录 | `export DOTNET_ROOT=~/.workbuddy/binaries/dotnet10` |
| 测试只在 CI 挂，本地全绿 | 行尾 / 路径 / 环境差异 | 见 `baseline.md` §6 |
| `NETSDK1004: 找不到资产文件` | 删过 `obj/` | `dotnet restore` |
