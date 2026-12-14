# TapBar

TapBar 把两个独立工具放在 Windows 11 主任务栏的隐藏图标箭头左边。左侧是 ScreenTap，右侧是 EtherTap。右键打开设置，可以分别启用两个按钮。

| 工具 | 操作 | 效果 |
| --- | --- | --- |
| ScreenTap | 点击显示器图标或按 Win + Alt + L | 仅启用独立的 Parsec 虚拟屏，保持 Windows 显示输出和系统运行 |
| ScreenTap | 再按快捷键、按本地普通键、点击鼠标或持续移动鼠标 | 尝试恢复原有实体屏布局，移除本次创建的虚拟屏 |
| EtherTap | 点击网口图标 | 启用或禁用选中的物理以太网卡 |

**切屏不会锁定电脑。** 离开座位前请按需使用 Windows 自带的 Win + L。禁用网卡会中断该网卡承载的连接，远程操作时请留意。

## 安装与依赖

Windows 11 x64。自包含版需要管理员权限，运行时无需另装 .NET。程序未签名。ScreenTap 使用已注册的 [Parsec Virtual Display Driver](https://support.parsec.app/hc/en-us/articles/32381178803604-VDD-Overview-Prerequisites-and-Installation)，本项目不分发该驱动。实测驱动版本为 0.45.0.0。没有驱动时可以使用 EtherTap。

从 EtherTap 更新时，请先关闭旧版登录启动并退出旧版。TapBar 第一次读取旧设置时会沿用网卡、图标尺寸、动画速度和隐藏偏好。登录启动需在新版中单独开启。

## 使用限制

- 默认连续移动同一只实体鼠标 0.5 秒恢复，设置里可以调整。跨设备移动不会累计。
- 与 Sunshine 使用不同的驱动。检测到其他串流虚拟屏时会让出布局控制。各串流程序的虚拟屏识别、远程 USB 转发、断开后恢复仍需在实际会话中验证。
- Windows 可能在创建虚拟屏的瞬间重排桌面。布局切换、显示器重新同步和恢复画面都需要时间。
- 定位依赖 Explorer 的任务栏结构。空间不足时隐藏图标以避开其他控件。重新运行程序可打开设置。

详见[使用说明](docs/使用说明.md)。历史版本见 [EtherTap v1.0.0](https://github.com/kezzy-kai/EtherTap/releases/tag/v1.0.0)。

## 构建

在 Windows x64 上使用 .NET 10 SDK。

~~~powershell
dotnet publish TapBar.csproj -c Release -r win-x64 --self-contained true -p:PublishProfile=Windows-x64
~~~

输出位于 `artifacts/release/TapBar-2.0.0-preview.1-win-x64/`。登录启动需要单文件发布版。

## 许可证

[MIT](LICENSE)。Parsec VDD 独立安装，遵循其自身许可。
