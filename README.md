# 魔女之泉 3 Re:Fine（WitchSpring3 Re:Fine）修改器 v1.2.0

面向 Steam 单机游戏《魔女之泉 3 Re:Fine - The Story of Eirudy -》（AppID `1592520`，Unity 2019 Mono + BepInEx 5）的 **强类型游戏内插件 + 统一桌面安装/云存档备份管理器**。

## 核心特点

- **强类型直连游戏对象**：直接引用游戏 `Assembly-CSharp.dll` 访问 `MonoBehaviourSingleton<DataSet>.instance` 与 `DataSet.bs`，不依赖脆弱的字符串反射，改值后主动刷新游戏 HUD。
- **精致游戏内 5 页签界面**：左侧导航、分组卡片、开关按钮、实时战斗血条、物品动态搜索分页；西文/数字 Times New Roman + 中文仿宋，高分屏按高度自动缩放。
- **配套桌面管理器 GUI**：自动探测 Steam 游戏目录与 BepInEx 5 状态，可视化配置默认开关/热键/倍速/缩放，支持一键安装/卸载插件、查看日志与独立备份云存档。
- **v1.2.0 关键修复与升级**：
  - 修复游戏加速在暂停/过场动画（`Time.timeScale == 0`）时强行解冻的问题；
  - 修复无限 SP 关闭后永久停留在 `9999` 的问题（自动记录并还原原始 SP）；
  - 增强无敌模式覆盖范围至我方整个阵营（`teamNum == 0`，含主角艾露迪与召唤玩偶）；
  - `build.ps1` 移除路径硬编码，改为自动探测 Steam 库；
  - 新增统一风格桌面管理器 `ws3_trainer_gui.py` 与独立非云端云存档备份功能。

## 游戏内功能与热键

默认按 **`F1`** 打开/隐藏修改器窗口（可在设置页改为 `F1–F8`），按 **`F9`** 输出只读诊断日志至 `BepInEx\LogOutput.log`。

| 页签 | 功能 |
|---|---|
| 常用 | 金钱（设定 / +1万 / +100万）、灵魂与上限、灵魂石等级（0–3）、天数；一键满血满蓝、全属性 500、金钱 999,999、全部物品 +99 / +999 |
| 角色属性 | 切换队员，修改 HP/最大 HP/MP/最大 MP/STR/DEF/AGT/SP 并显示实际加成值；五类熟练等级（攻击/防御/制作/魔法/魔剑）；一键 9999 / 99 |
| 物品 | 从游戏物品表动态枚举，支持按名称或 ID 搜索、分页，单项 `+1 / +99 / 补到999`，批量添加 |
| 战斗 | 无敌模式（含召唤玩偶）、一击必杀、无限 MP、无限 SP（关闭自动还原）、游戏加速（1.5x–5.0x，不干扰暂停）、实时双方血条与单体秒杀 |
| 设置 | 界面缩放（0.8–2.0）、呼出快捷键、窗口位置重置、配置说明 |

## 使用方法

### 方式一：使用桌面管理器（推荐）

1. 前提：游戏根目录需已安装 [BepInEx 5 x64](https://github.com/BepInEx/BepInEx/releases/latest)（管理器会自动检测并在缺失时提供下载链接）。
2. 前往本仓库 [Releases](https://github.com/yizang215/witchspring3-trainer/releases) 下载 `WS3-Trainer-v1.2.0.exe`。
3. 双击运行，点击「安装并启动」（或先点「备份云存档」保留一份独立本地备份）。
4. 进入游戏后按 `F1` 打开修改器菜单。

### 方式二：手动安装 DLL

下载 Releases 中的 `WS3Trainer-v1.2.0.dll`，重命名为 `WS3Trainer.dll` 放入 `<游戏目录>\BepInEx\plugins\` 即可（若存在旧插件 `WitchSpring3GUIMod.dll` 请先停用/移走）。

### 命令行模式

```bash
python ws3_trainer_gui.py --install
python ws3_trainer_gui.py --uninstall
python ws3_trainer_gui.py --backup-saves
python ws3_trainer_gui.py --launch
```

## Steam 云存档兼容性说明

- AppID `1592520` 的 Steam Cloud 同步 `<Steam>\userdata\<账号ID>\1592520\remote\` 目录下的存档文件。
- 插件 `WS3Trainer.dll` 与配置 `ws3.trainer.enhanced.cfg` 仅存放在游戏安装目录 `BepInEx\` 内，**不会**向云存档目录写入任何额外文件。
- 桌面管理器的「备份云存档」功能将存档复制到独立的本地目录 `%LOCALAPPDATA%\WS3Trainer\backups\<时间戳>\`，原云存档目录零写入。
- 点击「安装并启动」/「Steam 启动」默认通过 `steam://rungameid/1592520` 启动游戏，确保 Steam 云存档正常拉取与上传。
- 改完数值后**需在游戏内正常存档**才会永久写入云存档。

## 自行编译与打包

需要本地已安装游戏与 BepInEx 5（提供编译引用）及 .NET Framework 4.x `csc.exe`：

```powershell
# 编译 DLL（自动探测 Steam 游戏目录，也可用 -GameDir 指定）
.\build.ps1

# 打包单文件桌面管理器 EXE
pip install pyinstaller
pyinstaller --noconfirm --onefile --windowed --name "魔女之泉3修改器" `
  --add-data "dist\WS3Trainer.dll;payload" ws3_trainer_gui.py
```

## 目录结构

```text
witchspring3-trainer/
├── src/
│   └── WS3Trainer.cs       # BepInEx 5 强类型游戏内插件源码
├── ws3_trainer_gui.py      # Tkinter 桌面安装/配置/云存档备份管理器
├── build.ps1               # 自动探测路径的 DLL 编译脚本
├── 启动修改器.bat           # Windows 便捷启动脚本
├── LICENSE                 # MIT 许可证
└── README.md
```

## 注意事项与免责声明

- 本工具仅适用于单机本地游玩与技术学习研究。
- 本仓库仅包含自研源码与文档，不包含任何游戏 DLL、BepInEx 本体、反编译产物或个人存档。
- 无敌模式会阻止剧情战中的「必败」判定，遇到需要剧情失败的战斗请暂时关闭。
- 「全部物品」会加入剧情关键道具，建议先点击「备份云存档」后再使用。
