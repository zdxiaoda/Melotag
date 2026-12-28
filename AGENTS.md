# AGENTS.md

面向开发者和自动化代理的项目说明。用户文档请回到 [README](README.md)。

## 项目结构

```
src/
  Melotag.Core/       标签模型、在线源、合并、重命名、LRC、更新检查（无 UI 依赖）
  Melotag.Tags/       TagLib# 读写实现
  Melotag.Storage/    settings.json、SQLite 历史、桌面平台路径
  Melotag.UI/         Avalonia 共享界面、三语资源、对话框、ViewModel
  Melotag.Desktop/    桌面入口（net10.0）
  Melotag.Android/    Android 头项目（net10.0-android，不在 Melotag.slnx 中）
tests/
  Melotag.Core.Tests/ 338 个单元测试
tools/
  Melotag.Probe/      在线源诊断
  Melotag.Branding/   LOGO / .ico / MSIX 图标生成
docs/dev/             签名、上架等开发文档
```

打包脚本与商店物料在独立仓库 [zdxiaoda/melotag-release](https://github.com/zdxiaoda/melotag-release)：
`packaging/`（Inno Setup、MSIX、RPM、Flatpak）与 `store/`（商店物料、截图、隐私政策、
Remotion 宣传片项目）。`release.yml` 发布时会把它 checkout 到主工作区的 `packaging/`
路径（sparse-checkout），因此各打包脚本的相对路径保持不变。

## 构建与测试

```bash
dotnet build Melotag.slnx
dotnet test  --solution Melotag.slnx
dotnet build Melotag.slnx -c Release

dotnet run --project src/Melotag.Desktop -- "D:\music"
dotnet run --project tools/Melotag.Probe -- "晴天" "周杰伦"
dotnet run --project tools/Melotag.Probe -- acoustid "/path/to/song.mp3"
dotnet run --project tools/Melotag.Branding -- emit .
# MSIX 图标生成需要先 checkout melotag-release 到 packaging/（见"项目结构"）：
dotnet run --project tools/Melotag.Branding -- msix packaging/windows/msix/Assets
```

测试使用 xUnit v3 与 Microsoft.Testing.Platform（见根目录 `global.json`），
`dotnet test` 需通过 `--solution` 或 `--project` 指定目标。

国内网络还原 NuGet 时使用镜像（不要把镜像配置提交成 `NuGet.Config`）：

```bash
dotnet restore Melotag.slnx \
  --source https://mirrors.huaweicloud.com/repository/nuget/v3/index.json
```

数据目录：`%APPDATA%\Melotag`（设置 `settings.json`、历史 `history.db`），可用 `MELOTAG_DATA_DIR` 覆盖。
Android 数据目录是应用私有空间 `files/data`。

## 代码约定

- .NET 10 / Avalonia 12 / CommunityToolkit.Mvvm / TagLib# 2.3 / SkiaSharp / Microsoft.Data.Sqlite。
- 可空引用类型已开启；新增代码尽量不引入警告。
- 用户可见文案统一放 `src/Melotag.UI/Localization/Strings*.resx`（中/日/英），不要在中途硬编码中文。
  繁体中文（zh-Hant）由简中资源经 OpenCC（`ChineseConversionService`）运行时转换，不维护第四份 resx。
- 逻辑判断不要依赖本地化后的状态文本；使用 `TrackStatus` 等枚举。
- 平台差异集中在 `IFileHandle`、`IPlatformHost`、`IFilePickerPlatform`、`ModalHost`。
- 修改 XAML 后至少在本地跑一次 `dotnet build`；UI 文案改动同时检查三种语言的 resx 键是否齐全。
- 生成资源：`tools/Melotag.Branding`（`emit` 生成 LOGO 与 `.ico`，`msix` 生成 Store 图标）。
- 品牌字体：`src/Melotag.UI/Assets/Fonts/ZCOOLQingKeHuangYou-Brand.ttf` 是 ZCOOL QingKe HuangYou（SIL OFL 1.1，
  授权文本同目录）的子集，只含品牌名与版本号用到的字形（`音签Melotag 0123456789.`），用于移动端顶栏标题与
  PC 状态栏右下角的版本号。品牌文字改动后要重新子集化：
  `pyftsubset <原字体> --text="音签Melotag 0123456789." --output-file=ZCOOLQingKeHuangYou-Brand.ttf --layout-features='*' --no-hinting`。
  品牌名（`App.Name` / `App.ShortName` / `App.WindowTitle`）不参与简繁转换，见 `Localizer.UnconvertedKeys`。
- 歌词等宽字体：`src/Melotag.UI/Assets/Fonts/MelotagLyricsMono-Regular.ttf` 是 Maple Mono Regular（SIL OFL 1.1，
  授权文本 `MapleMono-OFL.txt`）的 ASCII（U+0020–007E）子集，按 OFL 保留字体名要求重命名为 `Melotag Lyrics Mono`；
  `MonoFontFamily` 指向该字体，供歌词编辑器与详情页歌词框使用，中文由系统字体回落。

## 发布与打包

### 版本规则

- 应用版本只在 `Directory.Build.props` 的 `Version` 维护（当前 `2.0.0`）；桌面端、
  Android 的 `ApplicationDisplayVersion` 与默认 User-Agent 都由程序集版本自动派生，
  发布流水线也可用 `-p:Version=...` 覆盖。
- Android `ApplicationVersion`（versionCode）每次发布递增。
- MSIX 的 `Version` 必须是四段数字（例如 `1.2.1.0`），且高于商店已发布版本。

### 工作流

- `ci.yml`：Ubuntu + Windows 上 Release 构建并跑全部单元测试。
- `android.yml`：Android arm64/x64 APK；配置 Secrets 后使用固定签名。
- `release.yml`：
  - `publish` 矩阵构建 Windows x64/arm64 与 Linux x64；Windows 两个架构各出便携 zip 与安装包；
  - 独立 `msix` 作业合并两个架构的 MSIX 为 `.msixbundle`（未配置 `MSIX_*` 时跳过）；
  - 推 `v*` 标签或手动运行都会生成完整包集，并上传 `packages-<tag>` artifact；
  - 推标签或手动勾选 `publish` 时才创建/更新 GitHub Release；
  - 手动运行不勾选 `publish` 时只产出 artifact，不发布。

### 产物

| 产物 | 类型 | 说明 |
| --- | --- | --- |
| `Melotag-<ver>-win-{x64,arm64}.zip` | 框架依赖 | 单文件 exe，需要 .NET 10 运行时 |
| `Melotag-<ver>-win-{x64,arm64}-setup.exe` | 自带运行时 | Inno Setup 安装包（arm64 需 Inno 6.3+） |
| `Melotag-<ver>.msixbundle` | 自带运行时 | Microsoft Store 用，内含 x64 + arm64，需配置 `MSIX_*` Variables/Secrets |
| `Melotag-<ver>-linux-x64.tar.gz` | 框架依赖 | 单文件 + `.desktop` + `install.sh` |
| `melotag_<ver>_amd64.deb` | 框架依赖 | Debian / Ubuntu |
| `melotag-standalone_<ver>_amd64.deb` | 自带运行时 | Debian / Ubuntu（星火应用商店投稿用） |
| `melotag-<ver>-1.x86_64.rpm` | 框架依赖 | Fedora / RHEL 系 |
| `Melotag-<ver>-x86_64.AppImage` | 自带运行时 | 免安装 |
| `Melotag-<ver>.flatpak` | 自带运行时 | 依赖 Freedesktop 运行时 |
| `Melotag-<ver>-android-{arm64,x64}.apk` | Android | 固定签名后可直接升级 |
| `SHA256SUMS.txt` | 校验和 | 所有发布包 |

### 打包实现

打包脚本位于 [zdxiaoda/melotag-release](https://github.com/zdxiaoda/melotag-release) 仓库；
`release.yml` 的 `publish` / `msix` / `release` 三个作业会把它 checkout 到工作区
`packaging/` 路径后再执行，本地复现同样可以先 clone 到同级目录或 `packaging/` 路径。

- **Windows 安装包**：`packaging/windows/melotag.iss`（melotag-release 仓库），Inno Setup 6；CI 在 `windows-latest` 上生成。
- **MSIX**：`packaging/windows/msix/Package.appxmanifest` + `build-msix.ps1`；需要 Partner Center 的三个产品标识，见
  [Microsoft Store 上架指南](docs/dev/MicrosoftStore上架指南.md)。
- **Linux deb**：`melotag` 为框架依赖小包；`melotag-standalone` 复用 self-contained Linux 发布目录，自带 .NET 运行时，供星火应用商店投稿。
- **Linux RPM**：`packaging/linux/melotag.spec`，CI 用 `rpmbuild`。
- **AppImage**：self-contained Linux 发布 + `appimagetool`。
- **Flatpak**：`packaging/flatpak/io.melotag.app.yml` + Freedesktop 24.08 运行时。
- **商店物料与宣传片**：melotag-release 仓库的 `store/`（listing、截图、隐私政策、Remotion 宣传片项目）。
- **Android 签名**：`tools/create-android-keystore.sh` + 4 个 GitHub Secrets，见
  [Android 签名与发布](docs/dev/Android签名与发布.md)。

### Android 签名 Secrets

| Secret | 说明 |
| --- | --- |
| `ANDROID_KEYSTORE_BASE64` | 密钥库文件的 Base64 |
| `ANDROID_KEYSTORE_PASSWORD` | 密钥库密码 |
| `ANDROID_KEY_ALIAS` | 密钥别名 |
| `ANDROID_KEY_PASSWORD` | 密钥密码 |

密钥库和密码不要提交到仓库；丢失后同签名升级会失效。

### Microsoft Store 标识（Variables 或 Secrets）

| 名称 | 说明 |
| --- | --- |
| `MSIX_IDENTITY_NAME` | Partner Center 的 `Package/Identity/Name` |
| `MSIX_PUBLISHER` | Partner Center 的 `Package/Identity/Publisher` |
| `MSIX_PUBLISHER_DISPLAY_NAME` / `PUBLISHERDISPLAYNAME` | Partner Center 的 `PublisherDisplayName` |

工作流优先读取 Variables，其次读取 Secrets；当前仓库使用的是 Secrets，显示名 Secret 名为 `PUBLISHERDISPLAYNAME`。
未配置时 CI 跳过 MSIX，不影响其他包。

## 已知限制与技术备注

| 项 | 原因 |
|---|---|
| 桌面端指纹的解码依赖 | Windows 用系统 Media Foundation；Linux 依赖发行版 GStreamer 及解码插件（如 `gstreamer1.0-libav`），缺失时 AcoustID 源报错并提示安装，不随包附带二进制 |
| Android 单文件授权的连带改名 | 通过 `ACTION_OPEN_DOCUMENT` 选中的单个文件无法枚举同目录，`.lrc`/封面不会随音频一起改名；用「添加文件夹」导入即可 |
| Android 云盘改名 | 是否支持由 provider 的 `FLAG_SUPPORTS_RENAME` 决定，不支持时按文件失败并提示 |
| Android 改名后的历史记录 | 重命名会改变 `content://` URI，旧历史记录键不再匹配（与桌面改路径一致） |
| 全局查找替换 | 已由「批量编辑」（设为固定值 / 前后缀 / 字段内查找替换）覆盖 |
| 作词字段写入 | TagLib# 2.3 未暴露 Lyricist，改由 `TagLibTagStore` 按容器直写：ID3v2 `TEXT` 帧、Xiph `LYRICIST` 字段、APE `Lyricist` 项；MP4（`©wrt`）与 WMA（`WM/Writer`）语义存疑，不写；AIFF 在 TagLib# 中为 ID3v2.2，无法写入 `TEXT` 帧，也不支持 |
| DSF 写入 | 已用真实 DSD64 样本（decaud.io 公有领域 Goldberg 变奏曲样本，不入库）完成读写往返验证，含作词字段 |
| DFF（DSDIFF）/ TTA | TagLib# 2.3 未实现，`Create` 直接抛 `UnsupportedFormatException`，导入时按不支持扩展名跳过 |
| 多音轨音频 | TagLib 不支持按轨编辑，文件会被跳过 |

- 图像处理用 SkiaSharp（MIT）；ImageSharp 4.x 的许可门禁会在 Release 构建失败。
- AcoustID 指纹：不随包携带任何二进制。指纹计算用 AcoustID.NET（chromaprint 的纯 C# 移植，
  指纹与官方逐位一致，LGPL-2.1 独立程序集）；解码走平台系统组件——Windows 用系统 Media Foundation
  （NAudio 封装）、Linux 用系统 GStreamer（手写 P/Invoke）、Android 用 MediaCodec。
  Linux 缺解码插件时把系统报错上浮给用户（提示安装 gstreamer1.0-libav 等），不静默失败。
- 国内平台适配器只做只读搜索/歌词/封面查询，不内置任何版权内容。
- Avalonia 12：Fluent 主题拆分为独立包；`TextBox` 无 `Header`；DataGrid 列模板与默认编译绑定冲突（已关闭编译绑定）；拖放使用 `DragEventArgs.DataTransfer` + `DataFormat.File`。
- MusicBrainz 要求可识别 User-Agent；UA 固定为程序集版本派生的内置值（含仓库名），不提供用户设置。

## 文档索引

- [Android 签名与发布](docs/dev/Android签名与发布.md)
- [Microsoft Store 上架指南](docs/dev/MicrosoftStore上架指南.md)
- [Windows 自绘标题栏评估](docs/dev/Windows自绘标题栏评估.md)
- [功能清单与复刻方案](docs/功能清单与复刻方案.md)
- [跨平台重写方案](docs/跨平台重写方案.md)
- [项目图表](docs/charts.html)
- [品牌资源](docs/branding/)
