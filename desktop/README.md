# MailPolish Desktop · Windows 桌面版 Outlook 润色助手

参考 **Grammarly Desktop + Notion AI / Apple Writing Tools** 成熟桌面交互范式，专为 **Windows 桌面版 Outlook**（完整支持 Classic Outlook `OUTLOOK.EXE` COM 原地替换与原生 `Ctrl+Z` 撤销，兼容 New Outlook `olk.exe`）打造的零打扰邮件润色伴侣。

## 核心人机交互设计（零闪烁、零遮挡、零卡顿）

1. **右下角静稳停靠胶囊（Grammarly 范式）**
   - 稳稳固定在 Outlook 编辑区右下角，**打字全程纹丝不动、零闪烁、绝不遮挡文字**；平时仅占一个轻量圆角徽章，有建议时安静显示「`2 处建议`」；鼠标悬停才舒展「`✨ 改写`」「`中→英`」两个快捷入口。
2. **划词松手快捷条（Notion AI / Apple Writing Tools 范式）**
   - 打字期间绝不出现；当你用鼠标划选一段想润色的英文并松手时，选区正上方自动浮现不抢焦点的轻量工具条（`✨ 3方向改写` · `商务地道` · `委婉` · `精简` · `纠错`），点一下立即调用 DeepSeek Flash 出结果。
3. **精简聚焦的浮窗卡片 + 自动收起**
   - 把场景/力度收拢到单行工具栏，70%+ 空间留给改写成品；支持 **`Esc` 键** 或 **点击外部** 秒速收起；点「一键替换」写入 Outlook（自动保留签名/图片/历史邮件，原生 `Ctrl+Z` 可撤销）后**自动关闭浮窗并把焦点交还 Outlook**。
4. **高性能低占用**
   - 打字期间零 Outlook COM 调用，进程名/窗口句柄/COM 实例全缓存 + `BitmapCache(2.0)` 硬件阴影缓存。

## 编译与运行

在 Windows 上运行 `build.bat`（基于系统自带 `.NET Framework 4.8`，约 1 秒编出单文件 `bin\MailPolishDesktop.exe`，零外部依赖），双击运行即可。快捷键 **`Ctrl + Shift + M`** 随时唤出/收起。
