# QuickSale

QuickSale is a BepInEx plugin for **Apocalypter** that lets you sell a held item with a key press. The item’s sale value is paid out as Nuts dropped in front of the player.

## Features

- Press the configured key while holding a sellable item to sell it.
- Displays the sale amount in the item-use prompt.
- Uses the current merchant price from Merchant Rework when available.
- Falls back to the item’s `SellValue` multiplied by a configurable amount.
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

Edit `Apocalypter\BepInEx\config\local.quicksale.cfg` or use the game’s mod configuration menu if available.

| Section | Setting | Default | Description |
| --- | --- | --- | --- |
| General | `SellKey` | `C` | Key used to sell the held item. |
| General | `Apocasetter` | `true` | Shows QuickSale in the Apocasetter Mods menu. |
| Pricing | `UseMerchantReworkPrices` | `true` | Prefer Merchant Rework’s current merchant price when its pricing API is available. |
| Pricing | `FallbackSellMultiplier` | `0.8` | Multiplier for `SellValue` when no Merchant Rework price is available. Accepts values from `0` to `2`. |

If Merchant Rework is unavailable or cannot return a price for an item, QuickSale uses the fallback `SellValue` calculation. Items without a usable sale value cannot be sold.

## Build from source

The project targets `netstandard2.0` and references assemblies from the game installation. Build with the .NET SDK and set `GameDir` to the Apocalypter game directory:

```powershell
dotnet build -c Release -p:GameDir="C:\Path\To\Apocalypter"
```

The game directory should contain `BepInEx` and `Apocalypter_Data`. When its `BepInEx\plugins` directory exists, the build also copies the plugin to `BepInEx\plugins\QuickSale\QuickSale.dll`.
