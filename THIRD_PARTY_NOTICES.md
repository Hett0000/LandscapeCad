# 第三方组件与分发范围

| 组件 | 版本或来源 | 用途与许可材料 |
| --- | --- | --- |
| NetTopologySuite | 2.5.0 | 几何计算，见[许可文件](tools/lib/net48/licenses/NetTopologySuite.txt) |
| PDFsharp | 1.50.5147 | PDF 检查和合并，见[许可文件](tools/lib/net48/licenses/PDFsharp.txt) |
| System.Buffers / Memory / Numerics.Vectors / Runtime.CompilerServices.Unsafe | 4.5.1 / 4.5.4 / 4.5.0 / 4.5.3 | .NET Framework 运行依赖，见[许可及通知](tools/lib/net48/licenses/) |
| AutoCAD .NET API、Roslyn 和 Microsoft 引用包 | [包版本与校验值](tools/H2C-packages.sha256) | 本地编译，源码包不包含 SDK 文件 |
| Inno Setup | 6.7.3 | 生成 Windows 安装程序，使用前核对适用的工具许可 |

AutoCAD、天正及其运行模块由使用者另行安装。仓库不包含这些应用的安装介质、字体、客户工程及商业图案库。涉及第三方来源的模块、绘图仪模板、示例图和图片在公开分发前需由维护者核对授权范围。

LandscapeCad 自有代码和文档采用 [MIT 许可证](LICENSE)。各第三方组件的原有许可及版权声明继续适用。
