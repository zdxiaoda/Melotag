# 音签 Melotag

<p>
  <img src="docs/branding/melotag-logo.png" width="88" alt="音签 Melotag">
</p>

[GitHub 仓库](https://github.com/zdxiaoda/Melotag) · [Releases](https://github.com/zdxiaoda/Melotag/releases) · [更新日志](CHANGELOG.md) · [开发文档](AGENTS.md)

跨平台音乐标签编辑器，支持 Windows、Linux 和 Android。轻松整理音乐标签、封面与歌词，支持在线匹配、批量重命名、历史撤销与简繁转换。

## 项目优势

- **多端一致**：Windows、Linux 和 Android 共享统一的界面与操作体验。
- **轻量流畅**：基于 .NET 与 Avalonia，不使用 Electron 或 Chromium 外壳。
- **本地处理**：标签读写、保存和重命名都在设备上完成，无需上传音频。
- **高效整理**：支持批量匹配、批量保存、封面提取和模板/正则重命名。

## 下载与安装

前往 [Releases](https://github.com/zdxiaoda/Melotag/releases) 下载适合你设备的版本。

<a href="https://apps.microsoft.com/detail/9mz9zjfc75nm?referrer=appbadge&mode=full" target="_blank" rel="noopener noreferrer">
  <img src="https://get.microsoft.com/images/en-us%20light.svg" width="200" alt="从 Microsoft Store 获取">
</a>

Linux 用户也可从 [星火应用商店](https://www.spark-app.store/) 安装（包名 `melotag-standalone`，应用内直达链接 `spk://store/music/melotag-standalone`，[网页版应用目录](https://d.spark-app.store/amd64-apm/)）。

## 界面预览

![音签 Melotag 主界面](https://raw.githubusercontent.com/zdxiaoda/melotag-release/main/store/images/screenshots/zh-CN/01-main.png)

| 批量自动匹配 | 歌词编辑 |
| --- | --- |
| ![批量自动匹配](https://raw.githubusercontent.com/zdxiaoda/melotag-release/main/store/images/screenshots/zh-CN/02-match.png) | ![歌词编辑](https://raw.githubusercontent.com/zdxiaoda/melotag-release/main/store/images/screenshots/zh-CN/03-lyrics.png) |
| **重命名** | **设置** |
| ![重命名](https://raw.githubusercontent.com/zdxiaoda/melotag-release/main/store/images/screenshots/zh-CN/04-rename.png) | ![设置](https://raw.githubusercontent.com/zdxiaoda/melotag-release/main/store/images/screenshots/zh-CN/05-settings.png) |

## 功能

- **标签编辑**：读写标题、艺术家、专辑、专辑艺术家、年份、音轨、碟号、流派、注释、作曲、作词、歌词与封面，支持批量编辑、筛选、排序与自定义列。
- **在线匹配**：支持网易云音乐、QQ 音乐、酷狗、酷我、MusicBrainz、AcoustID、iTunes、Last.fm、LRCLIB 等来源；批量自动匹配带置信度阈值与确认队列，支持「指纹优先」与按文件夹的「专辑匹配」。
- **歌词与封面**：LRC 搜索、导入导出、时间标签整理与一键对齐；封面在线搜索、本地选择、批量提取与自动缩放。
- **重命名与转换**：模板与正则重命名，实时预览重名处理，可连带 `.lrc` 与封面；标签与文件名支持简繁转换。
- **体检与修复**：标签体检与一键修复（补封面/歌词、重排音轨号等）、乱码修复，并提供本地历史快照用于恢复。
- **保存与界面**：可选「保存前预览变更」；深色/浅色主题与中文 / 日本語 / English 界面；桌面端支持关闭到托盘与系统播放器试听。

## 支持的格式

MP3 / FLAC / APE / WavPack / MPC / OGG / Opus / MP4 / M4A / WAV / AIFF / WMA / DSF。

实际写入能力取决于 TagLib# 与容器；DFF/TTA（TagLib# 未实现）与多音轨文件有已知限制。

## 系统要求

- Windows 10 2004 或更高版本（x64 / arm64）
- Linux x64（AppImage / Flatpak 与 melotag-standalone 的 deb 自带运行时；melotag 的 deb / rpm / tar.gz 需要 .NET 10）
- Android 6.0 或更高版本

## 开发

构建、测试、打包、Android 签名与 Microsoft Store 上架说明见 [AGENTS.md](AGENTS.md) 和 [docs/dev/](docs/dev/)。

## 许可证

自 2.0.0 起，本项目使用 [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)（源码公开许可，不是 OSI 开源许可；1.x 版本继续使用 MIT）。
该许可对除 Anthropic, PBC 及其关联方以外的任何人授予与 MIT 相同的使用、修改、分发和销售权利，并明确保留针对 Anthropic 及其关联方的文本与数据挖掘等权利；完整条款见 [LICENSE](LICENSE)，许可文本来自 [the-shop/mitnc](https://github.com/the-shop/mitnc)。

Copyright (c) 2025-2026 zdxiaoda
