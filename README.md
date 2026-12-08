# Usagi Notes 乌萨奇便签

一款奶油黄色的中文 Windows 桌面便签。可以随手写一段文字、勾选待办，或让一张便签在指定时间浮到桌面。界面的兔子插画、图标和装饰用项目内的矢量路径绘制。

![主窗口，左侧是按日期筛选的便签，右侧是正文和待办清单](docs/界面.png)

## 安装和启动

适用于 Windows x64，发布包内含 .NET 10 桌面运行时。

| 下载文件 | 使用方式 | 数据位置 |
| --- | --- | --- |
| `UsagiNotes-1.0.0-win-x64-setup.exe` | 选择一个空文件夹安装，例如 `D:\Apps\Usagi Notes`。从开始菜单启动 | `%LOCALAPPDATA%\UsagiNotes` |
| `UsagiNotes-1.0.0-win-x64-portable.zip` | 完整解压到可写的本地目录，双击 `UsagiNotes.exe` | 程序旁的 `Data` 文件夹 |

免安装版依靠程序旁的 `portable.flag` 识别数据位置。两个版本均以当前 Windows 用户身份运行。安装版可在 Windows「已安装的应用」中卸载，便签保留在用户数据目录中。

## 日常使用

- **编辑**　按 Ctrl+N 新建便签，在标题和正文直接输入。点击「添加待办」创建可勾选的条目。右下角的「已保存」表示本次编辑已提交到 SQLite。
- **整理**　点击便签上的日期或优先级修改属性。在左侧按日期筛选，或按 Ctrl+F 搜索标题、正文和待办。编辑页底部的「历史」可预览、恢复该便签最近 120 个旧版本。
- **提醒**　从编辑页底部设置提醒时间，选择一次、每天、每周或每月。应用启动和从休眠恢复时检查逾期事项。同一便签错过多个周期会显示一次提醒，确认后跳到下一个未来周期。月末设置的提醒在短月份取最后一天，后续月份仍按原日期计算。
- **桌面**　拖动标题栏移动窗口，拖动边缘缩放。标题栏可切换置顶，设置中可调透明度。关闭窗口后仍在托盘运行。单击托盘图标重新打开，右键菜单中的「退出」结束进程。应用退出期间到期的提醒在下次启动时补发。
- **启动**　可在设置中选择随 Windows 登录启动。开启后，程序以托盘模式启动。移动免安装目录后，可在新位置重新设置此选项。
- **备份**　在设置中选择「备份」导出包含便签和历史的 `.usagi` 文件。「恢复」会替换当前便签和历史，请按需要先备份现有内容。程序会检查文件结构、SQLite 完整性及密文，再提交恢复。

## 离线与加密

应用使用本机 WPF、Windows 自带的 SQLite 和当前用户的 Windows 数据保护 API（DPAPI）。标题、正文、待办、分类、提醒时间和历史正文以密文写入数据库。SQLite 的表结构、记录 ID、修订顺序和是否存在提醒等管理信息可见。窗口位置、置顶和透明度等偏好保存在同目录的 `settings.json`。

备份与免安装数据均依赖原 Windows 用户的 DPAPI 密钥。请在同一 Windows 用户配置文件下恢复。复制到新电脑、重装系统或更换账户前，需要另行安排 Windows 用户密钥迁移。便签功能在本机运行，软件没有账号登录、飞书集成、在线 API、更新检查或应用遥测。

## 源码与构建

在 Windows x64 上安装 .NET 10 SDK。应用直接调用系统 SQLite，项目没有外部 NuGet 库依赖。首次自包含发布需要 SDK 对应的 Microsoft 官方运行时包。

```powershell
dotnet build UsagiNotes.slnx -c Release
dotnet run --project src/UsagiNotes.App
dotnet run --project tests/UsagiNotes.Checks -c Release
```

制作两个发行包需要 NSIS 3 Unicode 编译器。运行以下脚本后在 `dist` 查看结果。也可通过 `-Dotnet` 和 `-MakeNsis` 传入编译器完整路径。

```powershell
.\packaging\Build.ps1 -MakeNsis makensis.exe
```

| 目录 | 内容 |
| --- | --- |
| `src/UsagiNotes.App` | WPF 界面、原创素材、提醒弹窗、窗口布局和托盘 |
| `src/UsagiNotes.Core` | 数据模型、SQLite 事务、DPAPI 加密、备份恢复和重复提醒 |
| `tests` | 独立的核心逻辑与 Windows 桌面回归检查 |
| `packaging` | 自包含发布、中文安装器及卸载清单生成 |
| `docs` | 测试结果与交叉审核记录 |

测试或多配置运行可用环境变量 `USAGI_NOTES_HOME` 指定独立的本地数据目录。相同目录的第二个实例会唤起已有窗口。
