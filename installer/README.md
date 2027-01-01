# LandscapeCad 单文件安装与卸载

安装器 0.6.64 包含三套主程序集、属性文字双击菜单、H2C 工具和 PDF 绘图仪配置。[下载 GitHub 正式版](https://github.com/Hett0000/LandscapeCad/releases/latest)。安装程序和随包 DLL 未附发布者数字签名。不要同时加载独立版 AttributeInPlaceEditor。

0.6.63 及更早版本请手动安装本次更新。从 0.6.64 起可通过「设置 → 系统设置 → 检查更新」或 `LANDCAD_UPDATE` 获取新版。下载并校验成功后向导会提醒先保存图纸并退出 CAD 和天正。公开版不含示例工程、界面截图和外部 DWG 图库。

## 在目标电脑上

首页列出本机 AutoCAD 和天正版本。可以勾选一个或多个可用年份，首次默认全选，更新时记住上次成功安装的选择。向导仅为勾选的版本配置绘图仪并生成加载清单。更新时取消勾选会停止该版本自动加载，原有绘图仪和旧模块文件保留到整体卸载。卸载按钮作用于整个安装版。无需安装天正。安装前在日常绘图账户中启动一次各版 CAD 再退出。2020 至 2024 需要 .NET Framework 4.8。2025、2026 使用随 CAD 配置的 .NET 运行时。

- 为兼容旧安装版，继续使用原安装标识和目录 %APPDATA%\Autodesk\ApplicationPlugins\LandscapeCad2023.bundle。R23.1 加载 Contents\R23，R24.0 至 R24.3 加载 Contents\Windows，R25.0 至 R25.1 加载 Contents\R25。安装不修改 TRUSTEDPATHS、SECURELOAD、启动组或 Windows 默认打印机。
- 逐一读取已安装年份当前配置的 PrinterConfigDir 和 PrinterDescDir，找不到时查找语言目录下的 Plotters。选择版本后直接进入「安装汇总」，按所选年份列出自动识别的绘图仪目录，无需逐版确认。找不到目录时仍可安装主插件。首次使用出图功能会尝试用本机 CAD 模板创建配置。PC3 与 PMP 各自保护同名文件。图幅为 A0 至 A4，每类按 1/8 步进从原长到三倍长。
- 首张图纸就绪后自动显示「景观」侧栏。手动关闭后输入 LANDSCAPECAD 可再次打开。LANDCAD_HOSTINFO 检查实际加载的插件位置。若有旧版手动启动项，请先在 APPLOAD 中核对。
- 重新运行 Setup.exe，首页显示已安装版本。可直接更新或修复，也可点击「卸载已安装版本」，确认后留在当前窗口，按「继续安装」或「关闭」。仅识别当前用户同一安装标识下的安装版。独立文件夹版不受影响。也可从「已安装的应用」或开始菜单卸载。卸载时外部 PC3、PMP 按安装记录及校验值删除。已有文件、后来编辑的配置、个人注册表设置和用户另建的文件保留。安装目录中的随包示例及素材如需修改，请另存。

## 在开发电脑上

构建时从 `src/Compatibility/Hosts.xml` 生成版本和核心校验表。向导读取 Autodesk 的 AcadLocation 和天正各产品的 Location，并补查标准目录。通过 acad.exe 和 acdbmgd.dll 核对 CAD 版本，通过 TGStart.exe 和 tch_kernal.arx 排除残留登记。每个天正安装目录按已装 CAD 系列核对核心，多个 sys 目录合并显示。自定义路径缺少注册信息、启动程序改名或缺少核心文件时可能无法识别。

先按 docs/宿主与天正适配.md 完成三组编译、实测及 New-LandscapeBands.ps1 发布，再使用 PowerShell 7 从仓库根目录执行。

```powershell
./tools/Test-LandscapeInstaller.ps1
./tools/Test-LandscapeInstallerUI.ps1
./tools/Build-LandscapeInstaller.ps1
```

编译脚本使用 Inno Setup 6.7.3。首次构建按固定版本和 SHA-256 获取 NuGet 编译工具至 tools/obj/setup，也可传 -Compiler 指定 ISCC.exe。目标电脑无需安装编译器或自行解压。脚本从 build.json 中取出已核对的运行文件，附带打印配置、例图、库许可、截图、说明及 PackageContents.xml。改用新绘图仪前复核两个模板的校验值。变更宿主年份时应同步修改加载清单、注册表路径、宿主版本校验及安装标识。安装标识在同一 CAD 年份内保持稳定。

## 已验证范围

主插件通过本机 2023 和 2026 的核心控制台测试，详见 docs/宿主与天正适配.md。0.6.38 安装器曾在独立目录验证了从 0.6.37 更新、取消全部勾选、仅选 2026、记忆选择、卸载与用户文件保护。单选、多选均直接进入安装汇总，返回后保留勾选。模拟 2020 至 2026 全部安装时核对了 171 个静态文件、各版本启动加载标记、动态加载清单及各年绘图仪。模拟只选 2021、2023、2025 时检查了加载清单没有额外年份。测试使用独立应用标识和模拟打印机目录，跳过正式开始菜单及 CAD 进程检查。正式安装和卸载前仍需退出 CAD。实际桌面加载、天正会话、实体打印和其余 CAD 年份仍需验证。
