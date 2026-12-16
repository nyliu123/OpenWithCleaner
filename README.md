<div align="center">

<img src="assets/app.png" width="128" alt="OpenWith Cleaner 图标">

# OpenWith Cleaner

**软件已经卸载，为什么它还在「打开方式」里？**

专为 Windows 设计的失效应用关联清理工具，让文件重新交给正确的应用打开。

![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)
![C%23](https://img.shields.io/badge/C%23-WinForms-239120)
![Status](https://img.shields.io/badge/Status-Preview-orange)

[为什么需要它](#为什么需要它) · [功能特性](#功能特性) · [快速开始](#快速开始) · [从源码构建](#从源码构建)

</div>

## 为什么需要它

卸载软件，不等于卸载它留下的文件关联。

在 Windows 中，即使应用程序及其安装目录早已被删除，它仍可能出现在「打开方式」的应用列表中。原本整洁的选择器混入没有图标、没有名称、只有一串失效路径的条目；更糟糕的是，某些文件的默认应用仍然指向已经不存在的程序，导致双击文件无法正常打开。

<div align="center">
  <img src="assets/open-with-residue.png" width="420" alt="Windows 11 PDF 应用选择器中残留的已卸载 WPS 应用路径">
  <p><sub>真实案例：WPS 已卸载，但 ksolaunch.exe 仍出现在 PDF 文件的「建议的应用」中。</sub></p>
</div>

普通卸载器往往只关注安装目录和卸载记录；传统右键菜单管理工具又主要处理 Shell 扩展，而非文件关联。手动修改注册表则需要在多个位置追踪应用注册、扩展名和 ProgID，还可能误伤正常的默认应用。

**OpenWith Cleaner 希望解决的正是这些容易被忽略的系统残留。** 它不是又一个通用注册表清理器，而是聚焦于 Windows 文件关联与应用选择器的专用工具。

## 功能特性

| 功能 | 说明 |
| --- | --- |
| 建议的应用清理 | 检测并清理指向已不存在程序的 OpenWithList、OpenWithProgIDs 记录。 |
| 更多选项清理 | 检测失效的 Applications 注册记录，移除可确认无效的条目。 |
| 默认应用恢复 | 检测失效默认关联，逐项引导用户重新指定应用并校验结果。 |
| 实时搜索 | Ctrl+F 或搜索按钮；支持全部列或自选列，不区分大小写。 |
| 精确扫描 | 检查 HKCU、HKLM 及适用的 32/64 位注册表视图。 |
| 选择性清理 | 先扫描、后选择，不盲目删除所有匹配项。 |
| 备份与恢复 | 删除前保存注册表数据，支持从本地 JSON 备份恢复。 |
| Shell 刷新 | 清理后通知 Windows 更新文件关联。 |
| 原生图形界面 | 简体中文 WinForms 界面，异步扫描与操作日志。 |
| 轻量部署 | 纯 C#，无 PowerShell 脚本、无第三方 NuGet 依赖，无需联网使用。 |

### 为什么默认应用必须逐项处理？

普通残留可以批量清理，但默认应用承担着真正的文件打开行为，不能简单地一删了之。

```mermaid
flowchart TD
    A[选择一项失效默认关联] --> B[打开 Windows 默认应用设置]
    B --> C[重新指定有效应用]
    C --> D{新关联通过校验?}
    D -->|是| E[备份并清理适用的旧记录]
    D -->|否| F[重试或取消]
    F -->|重试| B
    E --> G[刷新并重新扫描]
```

程序不会伪造 `UserChoice` 的 Hash，也不会绕过 Windows 对默认应用的保护。重新指定应用由系统完成；对于可直接清理的普通旧关联，则在新关联校验成功后备份并移除。

## 快速开始

1. 运行 `OpenWithCleaner.exe`。涉及 HKLM 的清理时，请使用当前用户账户的管理员权限运行。
2. 点击「扫描残留」，查看失效应用路径、关联类型和文件扩展名。
3. 勾选需要清理的普通残留，点击「清理选中项」。
4. 对于标记为「需重新选择」的默认应用，每次仅选择一项，按提示重新指定默认应用。
5. 重新打开 Windows 的「打开方式」对话框，检查结果。

备份默认保存在：

```text
%LOCALAPPDATA%\OpenWithCleaner\Backups
```

如需恢复，使用程序中的「恢复备份」功能。请只导入可信的备份文件；恢复可能覆盖同名注册表值。

## 从源码构建

### 环境要求

- Windows 10 / 11 x64（主要面向 Windows 11）。
- .NET 11 SDK（项目目标框架为 `net11.0-windows`）。
- 无第三方 NuGet 包依赖。

在项目根目录打开终端：

```powershell
dotnet run
```

### 发布独立单文件 EXE

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish
```

生成文件：`publish\OpenWithCleaner.exe`。

该发布方式包含 .NET 运行时，目标计算机无需另行安装 .NET SDK 或 Desktop Runtime。运行时可能在临时目录提取原生库，这是 .NET 单文件部署的正常行为。首次构建可能需要联网还原运行时包。

## 项目结构

```text
OpenWithCleaner/
├── assets/
│   ├── app.ico
│   ├── app.png
│   └── open-with-residue.png
├── OpenWithCleaner.csproj
├── Program.cs
├── app.manifest
└── README.md
```

## 安全策略与当前边界

OpenWith Cleaner 优先确保清理的准确性，而不是追求删除数量。

- 仅自动清理可解析为本地固定磁盘绝对 EXE 路径、且确认目标不存在的记录。
- 不根据名称匹配盲目删除注册表项，不强制修改受保护的默认应用关联。
- 对于无法确定的孤立 ProgID、相对路径、AppX/MSIX、COM 或委托处理程序，当前版本采取保守策略。
- 「建议的应用」与「更多选项」的分类依据注册位置，可能与 Windows 实际显示不完全一致；尚未覆盖所有 Capabilities 注册与内部缓存。
- JSON 备份保存注册表数据及类型，不包含 ACL，也不能恢复 Windows 保护的 UserChoice。

当前为 **v0.3.0 预览版**，尚未完成 Windows 实机编译与运行验证，不承诺清除所有残留。建议先在虚拟机测试，并在清理前保留必要的系统备份。

## 反馈与贡献

如果遇到无法清除的应用条目、错误识别或默认应用恢复失败，欢迎通过 Issues 提交反馈。建议附上 Windows 版本、文件扩展名、残留应用路径及相关日志（请先移除个人信息）。也欢迎通过 Pull Request 改进识别规则、兼容性与界面体验。

---

<div align="center">
<sub>让已卸载的软件，真正从「打开方式」中消失。</sub>
</div>

## 搜索与筛选

点击「搜索」或按 `Ctrl+F` 打开搜索栏。默认匹配全部数据列；取消「全部列」后可勾选任意组合的状态、类型、扩展名、程序 / ProgID、失效路径、注册表位置。关键词实时、不区分大小写地匹配子串。清空或关闭搜索恢复全部结果；搜索栏内按 Esc 也可关闭。筛选隐藏的项目自动取消勾选，全选与清理仅作用于当前显示的项目。重新扫描保留搜索条件，但重置勾选。
