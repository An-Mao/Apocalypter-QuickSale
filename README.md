# QuickSale

QuickSale is a BepInEx plugin for **Apocalypter** that lets you sell a held item with a key press or open a shop to buy items using Nuts.

## Features

- Press the configured key while holding a sellable item to sell it.
- Displays the sale amount in the item-use prompt.
- Press I to open the ammunition shop and buy 1, 10, or 100 default stacks of vanilla ammunition.
- Recognized ammunition is added to the player's reserve ammo first; excess rounds are dropped on the ground. If the reserve variables cannot be resolved, the full ammo purchase is dropped as an item. Explosives such as grenades are dropped as physical items.
- Uses Apocasetter's wasteland theme assets and displays 3D item previews.
- Re-scans loaded ammunition objects with the game's `Ammo` FSM and `ammo_player` variable every time the shop opens instead of reusing a previous catalog; it does not additively load game scenes.
- Recognized ammunition without a native `BuyValue` or readable `Value` FSM price remains visible in the catalog, marked as unpriced and unavailable for purchase.
- Native ammo `BuyValue` uses the configurable fixed multiplier (default `1.8`) instead of a random multiplier each time the shop opens; the shop then applies its existing 1.2 markup and deducts the price from the player's Nuts balance.
- Merchant Rework's price is used when selling held items, when available.
- Falls back to the item's `SellValue` multiplied by a configurable amount when calculating proceeds from held-item sales.
- Avoids triggering Apocrafter’s C-key crafting action when C is used to sell a held item.

## Requirements

- Apocalypter
- BepInEx 5
- Optional: Merchant Rework for its current merchant prices
- Optional: Apocrafter (the crafting-key compatibility hook is applied when it is loaded)

## Installation

1. Install BepInEx 5 for Apocalypter.
2. Download or build `QuickSale.dll`.
3. Copy `QuickSale.dll` into `Apocalypter\BepInEx\plugins\QuickSale\` (create the `QuickSale` folder if needed).
4. Start the game. QuickSale creates its configuration file on first launch.

## Configuration

Edit `Apocalypter\BepInEx\config\dev.anye.apocalypter.quick_sale.cfg` or use the game’s mod configuration menu if available.

| Section | Setting | Default | Description |
| --- | --- | --- | --- |
| General | `SellKey` | `C` | Key used to sell the held item. |
| General | `ShopKey` | `I` | Key used to open the QuickSale shop; Escape also closes it. |
| General | `NutsBalanceVariable` | `Money` | PlayMaker global integer holding the player's Nuts balance; the base game uses `Money`. |
| General | `Apocasetter` | `true` | Shows QuickSale in the Apocasetter Mods menu. |
| Pricing | `UseMerchantReworkPrices` | `true` | Prefer Merchant Rework’s price when selling held items and its pricing API is available. |
| Pricing | `FallbackSellMultiplier` | `0.8` | Multiplier for `SellValue` when no Merchant Rework price is available. Accepts values from `0` to `2`. |
| Pricing | `NativeBuyValueMultiplier` | `1.8` | Fixed multiplier used for native ammo `BuyValue` instead of the game's random multiplier. Accepts values from `0.1` to `5`. |

If Merchant Rework is unavailable or cannot return a price for an item, QuickSale uses the fallback `SellValue` calculation. Items without a usable sale value cannot be sold.

## Build from source

The project targets `netstandard2.0` and references assemblies from the game installation. Build with the .NET SDK and set `GameDir` to the Apocalypter game directory:

```powershell
dotnet build -c Release -p:GameDir="C:\Path\To\Apocalypter"
```

The game directory should contain `BepInEx` and `Apocalypter_Data`. When its `BepInEx\plugins` directory exists, the build also copies the plugin to `BepInEx\plugins\QuickSale\QuickSale.dll`.
