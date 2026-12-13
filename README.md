# Kerosene for Stream Deck

Assign Kerosene trainer actions to Elgato Stream Deck keys on Windows. Browse the trainer menu or search for an action such as **Clear Wanted Level**. Configure your keys with the game closed, then use them while playing.

## Install

1. Install Stream Deck 6.6 or later and the Microsoft .NET 8 x64 runtime for Windows.
2. Download **dev.kerosene.controls.streamDeckPlugin** from the release and double-click it to install.
3. In the Stream Deck app, drag **Kerosene → Kerosene menu action** onto a key. Choose a trainer action and optionally enter a custom key title.
4. With a bridge-enabled trainer, keep the game in the foreground and the trainer menu closed when pressing a key.

Offline setup works immediately. In-game actions require Kerosene's Stream Deck bridge.

[Download the latest plugin release](https://github.com/Daniel210191/Kerosene-Stream-Deck/releases/latest) · [Kerosene upstream](https://github.com/ACDevkit/Kerosene)

## Using keys

- Click a submenu to browse it. Use the small arrow beside a submenu to bind a key that opens it in game.
- A toggle switches its current state. Numeric controls use Kerosene’s normal key-binding behavior, advancing one step and wrapping from maximum to minimum.
- The plugin remembers page and action identifiers. Reordering the menu preserves assignments. A missing or ambiguous action produces an alert.
- Each compatible trainer session supplies its menu pages and available rows. Opening a page refreshes its current contents. Some rows depend on game state. The plugin keeps the last catalog under `%LOCALAPPDATA%\Kerosene\StreamDeck\catalog-v1.json` for offline use.
- The plugin interface follows the Stream Deck language. English, German, French, Spanish, Japanese, Korean, Simplified Chinese and Traditional Chinese are included. Live trainer labels use Kerosene’s language.

## Build the Stream Deck plugin

Use the .NET 8 SDK and Elgato Stream Deck CLI. From the repository root run the following in PowerShell.

```powershell
dotnet publish Host -c Release -o dev.kerosene.controls.sdPlugin/bin -p:DebugType=None -p:DebugSymbols=false
streamdeck validate dev.kerosene.controls.sdPlugin
streamdeck pack dev.kerosene.controls.sdPlugin
```

The packaged offline catalog was generated from Kerosene’s simulator. To regenerate it, run a bridge-enabled development build of the simulator with `KEROSENE_SIM_DUMP=streamdeck`, capture stdout, and run `python catalog.py <dump-file> dev.kerosene.controls.sdPlugin/catalog.json`. To regenerate the icons, run `python icons.py` with Pillow installed.

To exercise registration, offline navigation and button rendering, use a fresh Windows test profile with the game closed, install the Python `websockets` package and run `python tests/offline.py dev.kerosene.controls.sdPlugin`.

## License

MIT. This independent plugin uses an offline menu catalog generated from Kerosene. The upstream copyright notice is included in [LICENSE](LICENSE).
