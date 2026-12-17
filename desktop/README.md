# MailPolish Desktop · Windows 桌面版 Outlook 悬浮润色助手

专为 **Windows 桌面版 Outlook**（完整支持 Classic Outlook `OUTLOOK.EXE` COM 原地替换与原生 `Ctrl+Z` 撤销，兼容 New Outlook `olk.exe`）打造的 **Grammarly 风格悬浮图标 + 悬浮气泡改写伴侣**。

## 核心特点

- **悬浮圆球跟随输入光标末尾**：打开 Outlook 新建/回复邮件输入时，Grammarly 风格圆球会平滑跟随在你光标所在的末尾右侧（带状态圆环与数字角标，靠近右边界自动避让不遮字，鼠标悬停或展开气泡时自动锁定位置不乱跑；右键圆球或托盘可一键切换为「固定编辑区右下角」）。
- **Grammarly 风格悬浮气泡卡**：悬停/点击圆球即弹出红删绿增 Diff 建议卡，支持一键原地替换（自动保留签名、图片和历史往来邮件，原生 `Ctrl+Z` 可撤销）。
- **DeepSeek Flash 多方向外贸改写**：默认使用 `deepseek-flash`（改写开启 `reasoning_effort: low` 轻量思考，实时检查保持极速非思考），一次给出 3 个差异鲜明的外贸/供应链专业方向（商务地道 / 高情商委婉 / 干练高效 / 坚定推进 / 致歉担责 / 关系维护），支持单卡片快捷微调与「中文直写英文」。
- **零外部依赖单文件 `.exe`**：基于 Windows 自带 `.NET Framework 4.8` WPF 编译，约 100KB，无需安装 Node / Python / Electron。

## 编译与运行

在 Windows 上双击或运行：

```bat
build.bat
```

编译完成后直接运行 `bin\MailPolishDesktop.exe` 即可：
- 首次启动点击右上角 `⚙` 填写你的 **DeepSeek API Key**（默认已选好 `deepseek-flash` + 轻量思考）。
- 全局快捷键 **`Ctrl + Shift + M`** 可随时唤出/收起悬浮面板；右下角系统托盘可切换深浅主题与开机自启。
