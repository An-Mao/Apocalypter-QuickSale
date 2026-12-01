# QuickSale

QuickSale 是一款适用于 **Apocalypter** 的 BepInEx 插件，让你按下快捷键即可出售手持物品，或打开商店用 Nuts 购买商品。

## 功能

- 手持可出售物品时按下设定的按键即可出售。
- 在物品使用提示中显示出售金额。
- 按 I 打开弹药商店，购买原版弹药 x1、x10 或 x100；商品按默认每组数量计价。
- 可识别的普通弹药优先加入玩家备用弹药，超出容量的部分掉落在地面；无法识别备用弹药变量时，整组弹药会作为物品掉落。手雷等爆炸物作为实体物品掉落。
- 商店使用 Apocasetter 的废土主题资源并显示商品 3D 模型预览。
- 每次打开商店都会重新扫描游戏中带有弹药 `Ammo` FSM 的对象（包括 `ammo_player` 变量），不会沿用上次目录，也不会附加加载游戏场景。
- 能识别但没有原版 `BuyValue` 或无法读取 `Value` FSM 价格的弹药仍会显示在列表中，并标记为暂无价格、暂不可购买。
- 原版弹药 `BuyValue` 使用配置中的固定倍率（默认 `1.8`），不再在每次打开商店时随机计算；商店再按现有规则加价 1.2 倍，并从玩家的 Nuts 余额中扣除。
- 出售手持物品时，如果 Merchant Rework 可用则优先采用它提供的价格。
- 计算手持物品出售所得时，备用方式是使用物品的 `SellValue` 乘以可配置倍率。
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

编辑 `Apocalypter\BepInEx\config\dev.anye.apocalypter.quick_sale.cfg`；如果游戏内提供配置菜单，也可以在那里修改。

| 分组 | 配置项 | 默认值 | 说明 |
| --- | --- | --- | --- |
| General | `SellKey` | `C` | 出售手持物品所用的按键。 |
| General | `ShopKey` | `I` | 打开 QuickSale 商店所用的按键；按 Esc 也可以关闭。 |
| General | `NutsBalanceVariable` | `Money` | PlayMaker 全局整数中保存玩家 Nuts 余额的变量名；原版游戏使用 `Money`。 |
| General | `Apocasetter` | `true` | 是否在 Apocasetter Mods 菜单中显示 QuickSale。 |
| Pricing | `UseMerchantReworkPrices` | `true` | 出售手持物品时，Merchant Rework 的价格接口可用则优先使用其价格。 |
| Pricing | `FallbackSellMultiplier` | `0.8` | 无法获取 Merchant Rework 价格时，乘以 `SellValue` 的倍率。可设为 `0` 到 `2`。 |
| Pricing | `NativeBuyValueMultiplier` | `1.8` | 原版弹药 `BuyValue` 使用的固定倍率，替代游戏中的随机倍率。可设为 `0.1` 到 `5`。 |

如果 Merchant Rework 未安装，或无法为物品返回价格，QuickSale 会使用备用的 `SellValue` 计算方式。没有有效售价的物品无法出售。

## 从源码构建

项目目标框架为 `netstandard2.0`，并引用游戏安装目录中的程序集。安装 .NET SDK 后，将 `GameDir` 指定为 Apocalypter 游戏目录并执行：

```powershell
dotnet build -c Release -p:GameDir="C:\Path\To\Apocalypter"
```

游戏目录应包含 `BepInEx` 和 `Apocalypter_Data`。如果 `BepInEx\plugins` 目录存在，构建过程还会自动将插件复制到 `BepInEx\plugins\QuickSale\QuickSale.dll`。
