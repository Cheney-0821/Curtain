
<div align="center">

<img src="assets/curtain-logo.png" alt="Curtain 应用图标" width="92" />

# Curtain

### 需要时保护隐私，不需要时保持清爽。

一款轻量级 Windows 磨砂隐私工具。单独遮挡指定窗口、一键保护整个桌面，或者在你离开工位时自动开启保护。

<p>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square" />
  <img alt="WinUI 3" src="https://img.shields.io/badge/WinUI-3-536DFE?style=flat-square" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-6A4C93?style=flat-square" />
  <img alt="Stable 0.4.4" src="https://img.shields.io/badge/release-稳定版%200.4.4-2e8b57?style=flat-square" />
</p>

**[下载 Windows 稳定版](https://curtain-updates.cheneylab.cn/beta/CurtainPrivacy-0.4.4-Setup.exe)** · **[GitHub 发布页](https://github.com/Cheney-0821/Curtain/releases/tag/v0.4.4)** · **[English](README.md)**

<sub>Windows x64 · 稳定版 · 支持 Windows 10 与 Windows 11</sub>

</div>

---

<div align="center">
  <img src="assets/02-window-shield.png" alt="Curtain 正在使用磨砂遮罩保护虚构演示窗口" width="920" />
  <sub>真实 Curtain 截图，Project Nimbus 是专为演示创建的虚构测试应用。</sub>
</div>

## 三种隐私保护方式

<table>
  <tr>
    <td width="33%" align="center"><b>点选目标窗口</b></td>
    <td width="33%" align="center"><b>细长条，一键开合</b></td>
    <td width="33%" align="center"><b>保护整个桌面</b></td>
  </tr>
  <tr>
    <td><img src="assets/01-picker.png" alt="Curtain 选窗模式高亮虚构测试窗口" width="390" /></td>
    <td><img src="assets/03-window-shield-closeup.png" alt="磨砂保护窗口与顶部细长条" width="390" /></td>
    <td><img src="assets/04-fullscreen-privacy.png" alt="Windows 11 桌面上的 Curtain 全屏磨砂保护" width="390" /></td>
  </tr>
  <tr>
    <td>鼠标悬停高亮目标窗口，再点击将其添加到 Curtain。</td>
    <td>通过窗口上沿的细长条，快速切换遮挡与恢复。</td>
    <td>一键遮挡桌面，多显示器也能一起保护。</td>
  </tr>
</table>

## 时钟屏保与定时开启

打开首页「保护屏幕」旁的下拉菜单，选「立即显示屏保」。时钟下方只显示 Claude Code 和 Codex 客户端实际返回的额度周期，每个 5 小时或 7 天周期一张卡片，显示已用百分比、进度条和重置时间。Codex 名称旁显示识别到的套餐，例如只返回周额度的 Pro 账号会显示「Codex · Pro」和周额度。重置时间按本地时间显示。按默认快捷键 `Ctrl + ↓`，或将鼠标移到屏幕上方并点击恢复按钮，即可返回桌面。

![屏保中的额度与 Codex Token 活动，图中为示例数据](assets/screen-saver-preview.zh-CN.png)

「Token 活动」可在 Codex 和 Claude Code 之间切换。Codex 显示账号的累计用量、单日峰值、最长任务、连续使用天数和最近 52 周的每日活动。Claude Code 没有提供历史用量接口，因此统计本机 Claude Code 日志中的输出 Token，显示本机累计、单日峰值、活跃天数和连续天数；Curtain 会在本地保存每日合计，Claude Code 清理旧日志后，已统计的日子仍会保留。悬停可查看单日 Token 数，点击热力图或「查看活动详情」可在右侧查看最近 26 周：可在圆点平面图和逐周升起的 3D 柱状图之间切换，并查看最忙一天、每周节律（各星期几的日均 Token）和每周 Token 趋势。你也可以在「常规 → 屏保」填写昵称，在屏保左上角显示名字和首字母头像。[查看交互动图](assets/screen-saver-activity.zh-CN.gif)

![屏保详情面板：Codex Token 活动的 3D 视图，图中为示例数据](assets/screen-saver-details.zh-CN.png)

右侧详情面板还有「本机存储」标签，面板内也可以切换 Codex 和 Claude Code，查看对应数据文件夹在此电脑上的占用：总占用、按类别（聊天记录、工作树或文件快照、可视化内容、插件与技能、其他）显示的占用条，以及 Codex 按月份、Claude Code 按项目的聊天记录明细。项目名取自会话日志中记录的工作目录。文件夹位置取自 `CODEX_HOME` 和 `CLAUDE_CONFIG_DIR` 环境变量，未设置时使用当前用户目录下的 `.codex` 和 `.claude`。面板打开期间在后台统计，最多每十分钟一次，也可以点击「刷新」。Curtain 只读取文件大小，不会修改或删除任何文件。

![详情面板的「本机存储」标签：左为 Codex，右为 Claude Code，图中为示例数据](assets/screen-saver-storage.zh-CN.png)

在「常规 → 屏保」把全屏保护样式设为「时钟与用量」，首页按钮、全屏快捷键和针对显示器的空闲保护就会使用屏保。「添加计划」可设置名称、启动时间和一周内的任意重复日期，每条计划都可以单独编辑、停用或删除。计划使用「保护屏幕」菜单选定的显示器，在 Curtain 运行期间按本地时间触发；已开启保护时跳过本次计划。

屏保通过本机已登录的 Claude Code 和 Codex 客户端查询订阅额度，显示期间每五分钟刷新，遇到已知重置时间会提前刷新。上次查到的额度会保存在本机，打开屏保时立即显示，新结果查到后原地更新；Claude Code 每次查询需要先启动客户端，通常要几秒。时钟右侧的「本机今日输出 Token」单独统计本机日志中当天生成的 Token，约每分钟刷新。

## 离开工位，隐私自动保护

Curtain 可以根据键盘、鼠标的无操作时长自动开启保护。**什么时候触发、保护哪些内容，都由你决定。**

<table>
  <tr>
    <td width="48%" align="center"><img src="assets/05-idle-settings.png" width="440" alt="Curtain 自动保护设置，包含触发时长和保护范围" /></td>
    <td valign="middle">
      <b>空闲自动保护</b>
      <ul>
        <li>可设置无操作 1、3、5 或 10 分钟后触发。</li>
        <li>选择保护已添加的窗口、所有显示器、主显示器或指定副屏。</li>
        <li>自动保护默认关闭，需要时自行开启。</li>
        <li>普通鼠标移动不会直接揭开全部遮罩。</li>
        <li>结束自动保护后，原本手动设定的保护状态保持不变。</li>
      </ul>
    </td>
  </tr>
</table>

## 轻巧，也足够实用

- **窗口分别保护：** 可以添加多个窗口，独立开合，不必模糊整个屏幕。
- **可调高斯模糊：** 设置全局默认效果，也可以为单个窗口自定义模糊程度和点击穿透。
- **可选点击穿透：** 保持磨砂遮罩可见的同时，继续操作受保护窗口。
- **灵巧的细长条：** 悬停、点击有轻微反馈，并跟随窗口移动、缩放。
- **全屏隐私：** 手动开启整个桌面的遮罩，支持多显示器。
- **空闲自动保护：** 在自动保护期间临时恢复某个窗口，下一次再次达到空闲时长会重新遮挡它。
- **更新不打扰：** 后台自动检查和下载更新，安装与重启由你确认。
- **最小化更顺手：** 最小化后保留在任务栏，点击关闭仍会收至系统托盘。
- **自动保存应用保护：** 重启后仍保留应用的保护设置和清晰区域。选择「移除保护」可一并清除。
- **诊断与反馈：** 保留本地诊断记录，按需生成并主动提交诊断包；上传失败时 ZIP 仍保留在本机。
- **全屏控件：** 鼠标移到屏幕上方四分之一区域可唤出恢复按钮；离开该区域或静止 1 秒后淡出。
- **自定义快捷键：** 全屏保护默认使用 `Ctrl+↓`，选窗默认使用 `Alt+S`，两者都可修改。鼠标后退/前进键可选作全屏开关，默认关闭。
- **原生 Windows 风格：** 使用 WinUI 3 与 Windows App SDK 构建。

## 安装与使用

1. 从上方下载 [Windows x64 稳定版安装程序](https://curtain-updates.cheneylab.cn/beta/CurtainPrivacy-0.4.4-Setup.exe)。安装包目前**未签名**，Windows 可能提示未知发布者；请核实来源，不要为了安装关闭系统安全防护。
2. 启动 Curtain，选择「添加窗口」或「保护整个屏幕」。
3. 如需离开工位后自动保护，在「设置」中开启空闲自动保护并选择时长及范围。

> 本版本源码提交 SHA 与安装包 SHA-256 会记录在 GitHub Release 发布说明中。

<details>
<summary><b>快捷键与兼容性</b></summary>

| 快捷键 | 作用 |
|---|---|
| <kbd>Ctrl</kbd> + <kbd>↓</kbd> | 切换全屏保护，或结束当前自动保护会话 |
| <kbd>Alt</kbd> + <kbd>S</kbd> | 开始选择窗口 |

两组快捷键均可自定义。鼠标后退/前进键可选作全屏保护开关，默认关闭。已保存的应用规则会持续保留，应用再次启动时重新绑定窗口；运行中的窗口列表则根据当前运行的应用重建。

Curtain 面向 Windows x64，最低支持 Windows 10 2004（build 19041）。

</details>

## 使用边界

Curtain 是一种**视觉隐私遮罩**，并非 Windows 系统锁屏，也不能阻止其他程序截图或录屏。

## 反馈与开源

Curtain 源码已在 GitHub 公开，并采用 **GPL-3.0-only** 许可证。欢迎通过 [GitHub Issues](https://github.com/Cheney-0821/Curtain/issues) 报告问题或提出改进建议。

在 Windows 上，将 .NET SDK 解压到项目的 `.local/dotnet` 后，运行 `.\scripts\verify.ps1` 即可用它构建和测试。构建脚本会把 NuGet 依赖、CLI 缓存和临时文件放在项目的 `.local` 下。单独运行命令也可以使用 `.\scripts\With-BuildEnvironment.ps1 { dotnet --info }`。

当前稳定版安装包与应用内更新源由上方官方更新域名提供。请查看 [GitHub 发布页](https://github.com/Cheney-0821/Curtain/releases/tag/v0.4.4) 获取版本说明、源码提交 SHA、资产校验值及 GitHub 下载。

## 许可

Curtain 自有代码采用 **GPL-3.0-only**，见 [LICENSE](LICENSE)。
第三方组件保留各自许可，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [licenses/third-party](licenses/third-party) 中的原文。

<sub>Curtain 为独立软件，与微软没有合作、赞助或官方认证关系。Windows 及其他第三方商标、图像属于各自权利人。文中真实 Windows 11 桌面画面仅用于展示 Curtain 的运行效果。</sub>
