# QuickSale

QuickSale 是一款适用于 **Apocalypter** 的 BepInEx 插件，让你按下快捷键即可出售手持物品。出售所得会以 Nuts 的形式掉落在玩家前方。

## 功能

- 手持可出售物品时按下设定的按键即可出售。
- 在物品使用提示中显示出售金额。
- 如果 Merchant Rework 可用，优先使用当前商人价格。
- 否则根据物品的 `SellValue` 和可配置倍率计算售价。
- 使用 C 键出售手持物品时，避免同时触发 Apocrafter 的 C 键制作操作。

## 运行要求

- Apocalypter
- BepInEx 5
- 可选：Merchant Rework，用于读取当前商人价格
- 可选：Apocrafter；插件加载后会尝试启用制作按键兼容处理

## 安装

1. 为 Apocalypter 安装 BepInEx 5。
2. 下载或自行编译 `QuickSale.dll`。
3. 将 `QuickSale.dll` 复制到 `Apocalypter\BepInEx\plugins\QuickSale\`（如有需要，请创建 `QuickSale` 文件夹）。
4. 启动游戏。QuickSale 会在首次运行时生成配置文件。

## 配置

编辑 `Apocalypter\BepInEx\config\local.quicksale.cfg`；如果游戏内提供配置菜单，也可以在那里修改。

| 分组 | 配置项 | 默认值 | 说明 |
| --- | --- | --- | --- |
| General | `SellKey` | `C` | 出售手持物品所用的按键。 |
| General | `Apocasetter` | `true` | 是否在 Apocasetter Mods 菜单中显示 QuickSale。 |
| Pricing | `UseMerchantReworkPrices` | `true` | Merchant Rework 的价格接口可用时，优先使用其当前商人价格。 |
| Pricing | `FallbackSellMultiplier` | `0.8` | 无法获取 Merchant Rework 价格时，乘以 `SellValue` 的倍率。可设为 `0` 到 `2`。 |

如果 Merchant Rework 未安装，或无法为物品返回价格，QuickSale 会使用备用的 `SellValue` 计算方式。没有有效售价的物品无法出售。

## 从源码构建

项目目标框架为 `netstandard2.0`，并引用游戏安装目录中的程序集。安装 .NET SDK 后，将 `GameDir` 指定为 Apocalypter 游戏目录并执行：

```powershell
dotnet build -c Release -p:GameDir="C:\Path\To\Apocalypter"
```

游戏目录应包含 `BepInEx` 和 `Apocalypter_Data`。如果 `BepInEx\plugins` 目录存在，构建过程还会自动将插件复制到 `BepInEx\plugins\QuickSale\QuickSale.dll`。
