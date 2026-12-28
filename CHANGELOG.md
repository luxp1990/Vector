# Changelog

本文件记录 Vector 的版本变更。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [Semantic Versioning](https://semver.org/lang/zh-CN/)。

This file records Vector version history. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and versions follow [Semantic Versioning](https://semver.org/).

Vector 是免费开源项目，采用 [MIT License](LICENSE)。
Vector is a free open-source project licensed under the [MIT License](LICENSE).

## [Unreleased]

## [2.2.9] - 2026-12-28

### Fixed
- 配置文件无法解析时，先把原 `config.json` 复制为带时间戳的 `config.json.corrupt-*` 再返回默认设置，避免下一次保存把仍可抢救的数据覆盖掉。若数据目录是程序目录，同时留下 `Vector.portable`，以免下次启动误判为非便携模式。
- When `config.json` cannot be parsed, Vector now copies it to a timestamped `config.json.corrupt-*` backup before returning defaults, so the next save cannot wipe recoverable data. If the data folder is the executable directory, `Vector.portable` is left in place so the next launch stays in portable mode.

### Changed
- `Vector.log` 超过 2 MB 时轮转为 `Vector.log.1`，只保留一份备份，避免托盘常驻进程把日志写到无限大。
- `Vector.log` rotates to `Vector.log.1` after 2 MB and keeps a single backup, so a long-running tray process cannot grow the log without bound.

## [2.2.8] - 2026-12-24

### 中文

- 切换便携模式后，本次运行的后续设置立即写到新目录；退出便携模式后不会重新生成旧配置。
- 热键编辑后恢复注册失败可以重试；导入被占用的全局热键时，不会留下旧绑定或阻塞本地快捷键。
- 贴图设置未能写入磁盘时，只提示本次运行生效，不再接着显示保存成功。

### English

- Switching into or out of portable mode immediately sends subsequent settings writes to the new location. A global hotkey that fails to re-register after editing can be retried; importing an occupied hotkey no longer leaves the previous binding active or blocks local shortcuts. Pin settings now display only the save-failure notification when they take effect in memory only.

## [2.2.7] - 2026-12-15

### 中文

- 全局热键在启动或系统恢复时注册失败（被占用）不再改写已保存的配置，冲突键会明确报告；设置保存失败（磁盘满/无写权限）不再假报成功，界面与 MCP 都会上报「仅内存生效」。
- 全局热键保存失败时注册、界面与配置文件三方一致回滚旧键，不再出现新键已生效而界面/配置显示旧键。
- MCP 删除快捷键/开关监听保存失败只通过 MCP 报错一次，不再先弹模态框阻塞响应、双重报错。
- 回归组 7 新增 7.2–7.11 锁定上述行为。

### English

- A global hotkey that fails to register at startup or after resume (already in use) no longer rewrites the saved preference, and the conflicting key is reported; settings save failures (full disk / no write permission) are no longer reported as success — the UI and MCP both surface them as active-in-memory-only. If saving a new global hotkey fails, registration, UI and config roll back to the old key consistently instead of the new key staying live while UI/config show the old one. MCP `delete_shortcut` / `set_listening` save failures are reported once through MCP, without a modal dialog blocking the response first. Regression group 7 checks 7.2-7.11 lock this in.

## [2.2.6] - 2026-12-14

### 中文

- 快捷方式（.lnk）分类只看目标路径，不再把启动参数拼进路径判断：指向带参数的程序、文件、文件夹或 Internet 快捷方式时类型判定更准；.lnk 互相循环引用时也会收敛回退，不再无限递归。
- 启动参数解析保留引号：带空格路径的参数、末尾带引号的参数与显式空参数 `""` 原样保留，不再被剥掉。
- 新增回归测试组 16、17 锁定上述行为。

### English

- Shortcut (.lnk) classification now reads only the target path instead of appending launch arguments, so links to programs, files, folders, or Internet shortcuts that carry arguments are classified correctly, and cyclic .lnk references terminate with a fallback instead of recursing forever. Launch-argument parsing preserves quoting — quoted paths with spaces, a quoted final argument, and an explicit empty argument (`""`) are kept as written. Regression groups 16 and 17 lock this in.

## [2.2.5] - 2026-12-12

### 中文

- **安全修复**：主界面导出配置此前会把 MCP token 明文写进导出文件；现与 MCP `export_config` 共用脱敏，导出的 `McpToken` 为 `***`，导入 `***` 时保留当前令牌。旧版导出的配置文件含明文 token，建议升级并轮换 token。
- README 对齐已发布版本与下载包；CI 新增回归测试宿主（契约/单元层），组 15 锁定导出脱敏行为；图标脚本去掉本机绝对路径，图标重新生成（16/32/48/256 四档）。

### English

- **Security fix** — UI config export previously wrote the MCP token in plaintext into the exported file; it now shares the MCP `export_config` masking, exporting `McpToken` as `***`, and importing `***` keeps the current token. Config files exported by older versions contain the plaintext token; upgrading and rotating the token is recommended. README aligned with the published release and packages; CI now builds and runs the regression-test host (contract/unit layer), with group 15 locking the export-masking behavior; icon script no longer uses a machine-local absolute path and icons were regenerated (16/32/48/256).

## [2.2.4] - 2026-12-03

### 中文

- 修复默认 Activate 策略在目标已运行时只激活旧窗口，导致新保存的工作目录和参数不生效。显式设置了工作目录时会按新目录新开实例；Toggle，以及未设置工作目录的快捷键，行为不变。
- 新增回归测试组 14，锁定上述判定。
- 从 2.1.0 直接升级还会带上 2.2.3 的热键录入修复。

### English

- Activate no longer short-circuits when a shortcut has a working directory, so a saved directory and arguments take effect by launching a new instance. Toggle, and shortcuts without a working directory, are unchanged. Regression group 14 locks the decision table. Upgrading from 2.1.0 also includes the 2.2.3 hotkey-capture fix.

## [2.2.3] - 2026-12-03

### 中文

- 热键录入期间临时注销全部 Win32 热键。在添加/编辑框或全局热键框里按下已占用组合（如 `Ctrl+1`）不再触发旧绑定；离开录入框后按原样恢复。
- 录完已占用组合并离开录入框时立即提示冲突；保存时的冲突校验仍作兜底。
- 挂起期间若其他流程改了热键，恢复时跳过已失效条目，不留下无人管理的注册。

### English

- While a hotkey capture box is focused, Win32 registrations are suspended, so pressing an already-assigned chord (such as `Ctrl+1`) no longer fires the old binding. Leaving the box restores them and reports a conflict immediately; save-time validation remains. Resume skips entries that changed during the suspend.

## [2.2.2] - 2026-11-30

### 中文

- 修复托盘「以管理员身份重启」的竞态：新进程会轮询等待单例锁释放（最长 5 秒），不再因旧进程未退出而直接自退。
- 贴图热键新组合注册失败时恢复此前的注册，避免旧热键已被注销后快捷键失效。
- 新增手势生命周期与 MCP 权限矩阵两组回归测试。

### English

- Elevated restart waits up to 5 seconds for the single-instance mutex instead of exiting while the old process still holds it. A failed pin-hotkey registration rolls back to the previous registration. New regression groups cover the gesture lifecycle and the MCP permission matrix.

## [2.2.1] - 2026-11-29

### 中文

- 修复正在编辑快捷键时，MCP 在外部删除条目会导致保存写错条目或崩溃。
- MCP 工具权限不再在连接建立时冻结，运行中修改立即生效。
- 退出改为有界同步等待，避免清理尚未完成进程就已退出。
- 鼠标手势钩子安装失败后可以再次启动。
- 设置保存的序列化移入锁内，避免并发保存互相覆盖。
- 程序集版本号对齐到 2.2.1。

### English

- Editing a shortcut no longer writes the wrong row or crashes when MCP deletes it externally. MCP tool permissions apply on the next call instead of freezing at connect time. Shutdown waits for cleanup with a bound. The gesture hook can be installed again after a failed install. Settings serialization happens under the save lock. Assembly version aligned to 2.2.1.

## [2.2.0] - 2026-11-27

### 中文

- 从此版起 Release 同时提供完整版与轻量版单文件：`Vector-v2.2.0-win-x64.zip` 与 `Vector-v2.2.0-win-x64-light.zip`。轻量版（framework-dependent）归属本版。
- 同标签纳入响应式窄屏布局、独立设置面板（`SettingsOverlay`）、自定义滚动条，以及列表名称/路径双行展示。这些改动此前误记在 v2.1.0。

### English

- First release with both packages, `Vector-v2.2.0-win-x64.zip` and `Vector-v2.2.0-win-x64-light.zip`. The framework-dependent light build belongs here. The same tag also adds the responsive narrow layout, Settings overlay, custom scrollbars, and the two-line target name/path display (previously listed under v2.1.0).

## [2.1.0] - 2026-11-26

### 中文

- Release 资产只有自包含完整版 `Vector-v2.1.0-win-x64.zip`，没有轻量包。已发布说明只描述该绿色版。
- 本标签纳入简体中文 / English 界面，以及原生 MCP 命名管道与 `--mcp-bridge`（写操作和执行默认关闭）。

### English

- Published asset is the self-contained `Vector-v2.1.0-win-x64.zip` only; there is no light package, and the release notes only describe that portable build. This tag includes the Simplified Chinese / English UI and the native MCP named-pipe server plus `--mcp-bridge` (write and execute off by default).

## [2.0.3] - 2026-11-25

### 中文

- Release 说明只描述自包含绿色版 `Vector-v2.0.3-win-x64.zip`（无轻量包），没有另列功能清单。
- 同标签提交还包括：贴图总开关热键、启动/撤销/恢复前的热键自检、注册失败时保留原热键并显示 Win32 错误码、注销失败写日志、导入前校验热键，以及贴图注册结果、导入编辑状态、幽灵撤销、全局热键显示和侧栏长文案换行等修复；并用 GitHub Actions 发布绿色版。

### English

- Release notes only describe the self-contained `Vector-v2.0.3-win-x64.zip` (no light package) and do not list a feature changelog. Commits in the tag also add the pin toggle hotkey, hotkey self-check before startup/undo/resume, preserving the previous hotkey and showing the Win32 error when registration fails, logging unregister failures, validating hotkeys before import, and fixes for pin registration result, import edit state, phantom undo, global hotkey display, and long sidebar labels, plus the GitHub Actions portable build.

## [2.0.2] - 2026-11-19

### 中文

- 多显示器跨屏手势轨迹完整显示：放宽 `WM_GETMINMAXINFO`，窗口与画布覆盖整个虚拟屏幕。
- 框选或手势截图后原位贴图。
- 125%–250% DPI 下像素级对齐，并修复剪贴板贴图在高分屏上发糊。
- 用 `DwmFlush` 消除截屏残影，并加上单飞守卫与 250ms 超时。
- 快捷键框选遮罩覆盖整块虚拟屏幕；剪贴板贴图落到鼠标所在显示器的工作区中心。
- 仓库没有 v2.0.1 的 tag 或 GitHub Release，因此不把它列为已发布版本。此前 README 写的 2026-09-29「空闲手势遮罩误报 `QUNS_BUSY`」修复，包含在 v2.0.2 的初始开源提交里。v2.0.2 说明中的「2.0.1 → 2.0.2」只是相对更早构建的对照。

### English

- Multi-monitor gesture traces cover the virtual screen (`WM_GETMINMAXINFO`), pins land on the captured rectangle, HiDPI alignment covers 125%–250% including clipboard pins, `DwmFlush` removes capture ghosts with a single-flight guard and a 250ms timeout, and the region overlay spans the virtual screen while clipboard pins center on the monitor under the cursor. There is no v2.0.1 tag or GitHub Release, so it is not listed as a published version. The idle-overlay `QUNS_BUSY` fix previously dated 2026-09-29 is in the v2.0.2 initial open-source commit. The note “2.0.1 → 2.0.2” only compares against an earlier build.
