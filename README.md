# EtherTap

在 Windows 11 主任务栏上单击切换物理以太网卡。按钮紧挨隐藏图标箭头，使用时无需打开网络设置。

| 已启用 | 已禁用 |
| :---: | :---: |
| ![已启用时提示点击禁用](docs/enabled.png) | ![已禁用时提示点击启用](docs/disabled.png) |

## 开始使用

1. 在 GitHub 仓库的 **Releases** 页面下载 Windows x64 压缩包，解压到固定目录。
2. 运行 **EtherTap.exe** 并确认 Windows 管理员权限。自包含版本无需安装 .NET。
3. 首次使用先右键打开 **设置**，确认选中的物理网卡。左键切换启用状态，按住移出再松开可取消。

**禁用网卡会中断经该网卡传输的连接**，包括远程桌面会话。程序退出时保留网卡当前状态。

## 功能

- 图标反映网卡管理状态。悬停提示显示当前操作和实际网卡名称。
- 支持指定网卡、自定义图标尺寸、动画速度和登录启动。
- 可选断线自动隐藏。主动禁用时仍保留按钮。因断线隐藏后，重新运行程序可打开设置。
- 在任务栏重建或显示变化后重新定位。再次启动可请求重建图标。

仅支持 Windows 11 x64 主任务栏。定位依赖 Explorer 的内部布局，系统更新、箭头不可见或空间不足都可能影响显示。发布的程序未签名。

参阅[使用说明](docs/使用说明.md)了解配置、登录启动、更新和卸载方式。

## 从源码构建

在 Windows x64 安装 .NET 10 SDK，进入仓库根目录，使用 PowerShell 执行以下命令。

~~~powershell
dotnet publish EtherTap.csproj -c Release -r win-x64 --self-contained true -p:PublishProfile=Windows-x64
~~~

输出文件为 `artifacts/release/EtherTap-1.0.0-win-x64/EtherTap.exe`。登录启动需要单文件发布版。

## 许可证

[MIT](LICENSE)
