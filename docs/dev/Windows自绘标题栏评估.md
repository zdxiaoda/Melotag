# Windows 自绘标题栏评估

结论：Windows 可以自绘标题栏，但 Avalonia 12.1.4 的 Win32 后端与 Linux（X11）走的不是同一条路径。
1.8.3 暂不在 Windows 启用，继续使用系统标题栏。

## Avalonia 12.1.4 的实际行为

Win32 后端（`src/Windows/Avalonia.Win32/WindowImpl.cs`）在客户区扩展后声明：

- `NeedsManagedDecorations => _isClientAreaExtended`：开启 `ExtendClientAreaToDecorationsHint` 后，
  Avalonia 会绘制 `WindowDrawnDecorations`。
- `RequestedDrawnDecorations => PlatformRequestedDrawnDecoration.TitleBar`：只请求标题栏，
  边框、阴影、缩放抓手仍由 DWM 绘制。

`Window.ComputeDecorationParts()` 只有在 `WindowDecorations == Full` 时才会启用标题栏部件。
于是有三种组合：

| 组合 | 标题栏 | 原生最小化/最大化/关闭 | DWM 边框/阴影 | 动效与 Snap Layouts |
| --- | --- | --- | --- | --- |
| `Full` + 扩展客户区 | Avalonia 绘制 | **仍然显示** | 有 | 保留 |
| `BorderOnly` + 扩展客户区 | 需自行放在客户区里绘制 | 隐藏 | 有 | 丢失（见下方已知问题） |
| `None` + 扩展客户区 | 需自行放在客户区里绘制 | 隐藏 | 无 | 丢失，圆角/投影也要自绘 |

`Full` + 扩展客户区时，原生标题按钮会与模板里的 `PART_MinimizeButton` / `PART_MaximizeButton` /
`PART_CloseButton` 同时出现，必须针对 Windows 隐藏模板中的按钮，只保留左侧的品牌与标题。
Avalonia 官方文档也明确说明：`WindowDecorations="Full"` 时系统按钮会与自定义标题栏并排显示。

标题栏拖动与双击最大化不依赖平台差异：在 Windows 上 `ElementRole="TitleBar"` 会命中
`HTCAPTION`，`WindowImpl.CustomCaptionProc` 已处理非客户区输入转发。

## 已知问题（12.1.4）

- `BorderOnly` 会丢失 DWM 的最小化/最大化/关闭动画（Avalonia issue #21212）。
  修复需要拦截 `WM_STYLECHANGING` 保留 `WS_CAPTION` 等样式（PR #21254），
  在 12.1.4 中未合入。
- Snap Layouts 悬停浮层只绑定原生最大化按钮；自绘按钮不会触发。
- 自绘标题栏里的按钮需要正确设置 `WindowDecorationProperties.ElementRole`，
  否则会被覆盖层拦截点击。

## 建议

- 1.8.3：Windows 保持系统标题栏。
- 若后续要统一：优先尝试 `Full` + 扩展客户区的混合方案——左侧绘制品牌图标与标题，
  右侧保留系统按钮。该方案保留原生动画、Snap Layouts 与圆角，改动量最小。
- 需要完全自绘（连按钮也自己画）时，用 `BorderOnly` + 扩展客户区，把标题栏画在客户区首行，
  并接受动画与 Snap Layouts 的缺失，或等待上游修复。
