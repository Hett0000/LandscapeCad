# LandscapeCad · 景观施工图 CAD 插件

**0.7.5** · 作者 H2C · Windows x64 · AutoCAD 2020–2026 完整版 · [MIT 免费开源](LICENSE)

LandscapeCad 把苗木布置、地被面积统计、铺装标注和工程出图集中在 AutoCAD 的「景观」侧栏。可以从一组 DWG 识别图框，生成图纸目录，再按选定图幅和打印样式批量输出 PDF。

[安装与卸载](installer/README.md) · [版本记录](CHANGELOG.md) · [开发与发布](docs/开发与发布.md) · [宿主适配](docs/宿主与天正适配.md) · [第三方依赖](THIRD_PARTY_NOTICES.md)

## 获取与运行

**[下载安装器 0.7.5](https://github.com/Hett0000/LandscapeCad/releases/download/v0.7.5/LandscapeCad-0.7.5-AutoCAD2020-2026-Setup.exe)** · [最新正式版与源码](https://github.com/Hett0000/LandscapeCad/releases/latest) · [查看构建说明](docs/开发与发布.md)

### 安装与更新

1. 在日常绘图账户下启动一次目标版本的 AutoCAD，保存工作并关闭 CAD 和天正。
2. 运行安装器，勾选 CAD 年份，核对安装汇总。可在同一安装器中更新、修复或卸载。
3. 重新启动 CAD。若侧栏未显示，输入 `LANDSCAPECAD`。输入 `LANDCAD_HOSTINFO` 后按 F2 可查看宿主、模块和天正加载状态。

**0.6.63 及更早版本**请手动安装 0.7.5。从 0.6.64 起，可在「设置 → 系统设置 → 版本与更新」检查更新，也可输入 `LANDCAD_UPDATE`。当前版本在设置页内下载并校验安装包，点击「启动安装程序」后自动关闭设置窗口。请保存图纸，关闭 CAD 和天正，再继续安装。

含天正标注的工程，请从能正常显示这些标注的天正版本启动 CAD。安装程序未签名，请核对来源和发布页的 SHA256SUMS.txt。

### 从源码编译

使用 Windows x64 和 PowerShell 7，在解压后的项目根目录运行以下命令，以 AutoCAD 2023 为例。

```powershell
./tools/Restore-LandscapeDependencies.ps1
./tools/Build-LandscapeCad.ps1 -AutoCADYear 2023 -SdkBand -WithTests -ProbeOnly
```

在 AutoCAD 中用 `NETLOAD` 加载 `src/LandscapeCad/bin/Release/R24.0/net48/LandscapeCad.dll`，输入 `LANDSCAPECAD` 打开侧栏。保留输出目录下的依赖文件。内置四种基础线图案，有外部 DWG 库时优先读取。

## 常用任务

在「设置 → 系统设置 → 关于」可查看当前加载版本、作者 H2C、MIT 开源协议和第三方许可入口。图层管理默认使用 JUND 2023 预设，按需创建缺失图层，已有图元不迁层。新建目录、表格和图库块参照仍使用 0 层。

| 任务 | 侧栏入口 | 操作 |
| --- | --- | --- |
| 项目初始化 | 设置 | 确认图层、绘图单位、出图比例、文字样式和快捷键 |
| 苗木布置 | 乔木灌木 | 登记苗木图块，沿线布置，检查标注并生成统计表 |
| 地被算量 | 灌木地被 | 提取封闭边界，批量标注面积，输出面积表 |
| 铺装施工图 | 铺装填充 | 维护物料规格，生成物料标注、填充、放样和波打线 |
| 辅助绘图 | 工具 | 使用方格网、实时坡度、图层控制和快速建块 |
| 图纸交付 | 管理出图 | 扫描工程，检查图签，插入目录，批量打印 |

### 第一次批量打印

用 `LANDCAD_PROJECT` 打开工程文件夹，核对图框和图号。可以用 `LANDCAD_DIRECTORY` 放置目录，或勾选图纸后进入 `LANDCAD_BATCHPLOT`。打印列表支持逐页指定图幅和样式。建议先选一页输出到空文件夹，检查图签、字体、外参和尺寸。

**同名 PDF 默认会被替换。** 开始打印前请确认保存位置。上次的设备、样式、命名和输出设置会被记住。打印报告支持单独重打失败页。

## 兼容性

| CAD 年份 | 模块 | 运行时 | 本版验证 |
| --- | --- | --- | --- |
| 2020 | R23 | .NET Framework 4.8 | SDK 编译 |
| 2021–2024 | Windows | .NET Framework 4.8 | 2023 核心控制台 |
| 2025–2026 | R25 | .NET 8 目标，使用 CAD 自带运行时 | 2026 核心控制台 |

同系列其他年份、其他天正版本及实体打印机仍需分别验证。详细功能和历次测试记录见[使用手册](src/LandscapeCad/README.md)。

## 源码与资源

本仓库提供源代码、构建工具、测试代码和安装脚本。源码压缩包不含安装程序、客户图纸、内部交接包、商业图库及厂商运行环境。可独立编译主程序集。完整安装版还需要获准分发的图案、示例和打印配置，详见[开发与发布](docs/开发与发布.md)。

## 许可

LandscapeCad 自有代码和文档采用 [MIT 许可证](LICENSE)，可免费使用、修改、分发和商用。分发时请保留版权和许可声明。[第三方组件](THIRD_PARTY_NOTICES.md)按各自许可使用。AutoCAD 和天正需单独安装和授权。
