# STARS Keyboard Translator

Use your **Virtual Controller Supply STARS keyboard** with the **[vice](https://pharr.org/vice/) ATC simulator**.

The red function keys on the STARS keyboard (INIT CNTL, MULTI FUNC, DCB, RANGE, and the rest) work great in CRC, but vice ignores them. This little tray app fixes that: while vice is on screen, it quietly turns each red key into the key vice expects.

---

## Why the red keys don't work in vice

The STARS keyboard is really **two devices in one**:

| Key color | What Windows sees | Works in vice? |
|---|---|---|
| 🔵 **Blue keys** (letters, numbers, Enter, Clear...) | A normal keyboard | ✅ Yes, already |
| 🔴 **Red keys** (INIT CNTL, DCB, RANGE...) | Buttons on a game controller | ❌ No, until now |

CRC was built to understand those controller buttons. vice only listens to the keyboard, so the red keys do nothing. The translator listens for the buttons and presses the matching keyboard keys for you.

---

## Getting started

1. **Download `StarsViceTranslator.exe`** from the [latest release](https://github.com/Nikolai558/STARS-Keyboard-Translator/releases/latest).
2. **Put it anywhere you like**, such as your Desktop or a `Tools` folder. There's nothing to install.
3. **Double-click it.** A small round **S** icon appears in your system tray (bottom-right, near the clock; it may be hidden under the **^** arrow).
4. **Start vice** and use your STARS keyboard as normal.

That's it. 🎉

> **Windows protected your PC?** If Windows shows that blue box the first time, click **More info → Run anyway**. It appears because the app isn't code-signed.

> 💡 **Where to keep it:** pick a folder you own, like `Documents\STARS Translator`. Folders such as `Program Files` work too, but Windows will ask for permission if you ever edit the key map.

---

## Two ways to run it

Pick whichever suits you. Both work the same once vice is open.

### Option 1: Leave it running all the time

Just start it and forget about it. It barely uses anything and only does something while vice is the window in front.

To have it start automatically with Windows: press `Win + R`, type `shell:startup`, press Enter, and put a shortcut to the app in the folder that opens.

### Option 2: Open it together with vice

Make one shortcut that opens the translator *and* vice. When you close vice, the translator closes too.

1. Right-click your **vice** shortcut on the desktop → **Properties**.
2. Change **Target** to the translator, followed by `--launch` and vice's location. For example:

   ```
   "C:\Users\you\Documents\STARS Translator\StarsViceTranslator.exe" --launch "C:\Program Files (x86)\Vice\Vice.exe"
   ```

3. If your old target had anything after `Vice.exe` (like `-server 1.2.3.4`), add it on the end. It's passed along to vice.
4. Click **OK**. Want vice's icon back? Click **Change Icon...** and browse to `Vice.exe`.

If the translator is already running (say you also use Option 1), the shortcut simply opens vice.

---

## The tray icon

The icon's color tells you what's happening at a glance:

| Icon | Meaning |
|---|---|
| 🟢 **Green** | vice is in front, so red keys are being translated |
| ⚪ **Gray** | Waiting: vice isn't the window in front, so the keys are left alone |
| 🔴 **Red** | Translation is turned off, or the STARS keyboard isn't plugged in |

**Right-click** the icon for the menu:

- **Translate keys**: turn translation on or off (double-clicking the icon does the same)
- **Open key map file**: change which key does what (see [Customizing](#customizing-the-keys))
- **Reload key map**: apply your changes without restarting
- **Exit**: close the app

The translator only ever acts while **vice** is the window you're using. Everywhere else, your keyboard behaves exactly as normal.

---

## What each red key does in vice

<details>
<summary><b>Click to see the full key list</b></summary>

| STARS key | Becomes | | STARS key | Becomes |
|---|---|---|---|---|
| Beacon readout (top-left) | Ctrl + F1 *(hold)* | | INIT CNTL | F1 |
| CNTR | Ctrl + F2 | | TRK RPOS | F2 |
| MAPS | Ctrl + F3 | | TRK SUSP | F3 |
| WX | Ctrl + F4 | | TERM CNTL | F4 |
| BRITE | Ctrl + F5 | | HND OFF | F5 |
| LDR | Ctrl + F6 | | FLT DATA | F6 |
| CHAR SIZE | Ctrl + F7 | | MULTI FUNC | F7 |
| SHIFT | Ctrl + F8 | | F8 | F8 |
| DCB | Ctrl + F9 | | Δ (delta) | ` (backtick) |
| RNG RING | Ctrl + F10 | | F9 | F9 |
| RANGE | Ctrl + F11 | | F10 | F10 |
| PREF SET | Ctrl + F12 | | CA | F11 |
| SITE | Ctrl + F14 | | F12 | F12 |
| TGT GEN | F15 | | F13 | F13 |
| MIN | End | | F14 | F14 |
| | | | F16 | F16 |

**Not used in vice:** CORE, SIGN ON, ACTIVATE, MODE, and the blank keys. vice doesn't have these functions, so they're simply ignored.

**Good to know:** LDR, CHAR SIZE, SHIFT, RNG RING, RANGE, PREF SET and SITE only work while vice's DCB menu bar is showing. Press **DCB** to show it.

These match vice's own key layout, so anything in the [vice manual](https://pharr.org/vice/) that says "press [INIT CNTL]" just works with the real key.

</details>

---

## Customizing the keys

Most people never need to change anything. But if you want to:

1. Right-click the tray icon → **Open key map file**.
   The first time, this creates `vice-keymap.json` next to the app and opens it.
   If the app is in a protected folder (like `Program Files`), Windows asks for permission first. Say **Yes** and you're set; say **No** and you'll be asked to move the app somewhere you own.
2. Find the key you want and change its `"keys"` value, for example `"keys": "Ctrl+F2"`.
   Use `null` to make a key do nothing.
3. Save the file, then right-click the tray icon → **Reload key map**.

Want to go back to the original layout? Just delete `vice-keymap.json`; the app has a built-in copy.

---

## Building the app

You only need this if you want to build it yourself. Otherwise, just download it from [Releases](https://github.com/Nikolai558/STARS-Keyboard-Translator/releases/latest).

You'll need the free [.NET SDK](https://dotnet.microsoft.com/download) (version 10 or newer). Open a terminal in this folder and run **one** of these:

**Small version** (about 250 KB): for a PC that has the .NET Desktop Runtime (version 10 or newer) installed. Most PCs with other .NET apps already do, and if not, Windows offers a download link the first time you run it.

```powershell
dotnet publish src\StarsViceTranslator -p:PublishProfile=SingleFileSmall
```

**All-in-one version** (about 50 MB): runs on any 64-bit Windows 10/11 PC with nothing else installed. Best for sharing with friends.

```powershell
dotnet publish src\StarsViceTranslator -p:PublishProfile=SingleFile
```

Your app appears in `src\StarsViceTranslator\bin\publish\` as a single `StarsViceTranslator.exe` file.

**Just want to try it from the source?** Run `dotnet run --project src\StarsViceTranslator`. Press **Ctrl + C** in that terminal (or use **Exit** in the tray) to stop it.

---

## Troubleshooting

**The icon stays gray even though vice is open.**
Click on the vice window so it's the one in front. The translator only works while vice has focus.

**My shortcut opens vice, but the translator closes right away.**
Check that the shortcut points at `StarsViceTranslator.exe` first, with `--launch` and then the path to `Vice.exe`.

**The icon is red and says the keyboard isn't found.**
Check the STARS keyboard is plugged in. The app notices within a few seconds once it is.

**A key does nothing in vice.**
If it's one of the DCB keys (RANGE, RNG RING, and so on), press **DCB** first so the menu bar is showing. Also make sure **Translate keys** is ticked in the tray menu.

**The Δ key types the wrong character.**
The delta key is sent as the backtick key, which assumes a US keyboard layout in Windows.

---

## What's in this project

| Folder | What it is |
|---|---|
| `src/StarsViceTranslator` | The tray app you'll actually use |
| `src/StarsKeyMapper` | A helper tool that records what every STARS key sends. It's how the key list above was worked out, and it's handy if your keyboard ever behaves differently |
| `src/StarsKeyboard.Input` | Shared behind-the-scenes code for reading the keyboard |

---

## Thanks

- [vice](https://pharr.org/vice/) by mmp and contributors, the ATC simulator this is built for
- [Virtual Controller Supply](https://docs.virtualcontrollersupply.com/stars/keymap), maker of the STARS keyboard
- [CRC](https://docs.virtualnas.net/crc/overview/), the VATSIM client the keyboard was designed around

*This is an independent hobby project and isn't affiliated with vice, Virtual Controller Supply, VATSIM or CRC.*
