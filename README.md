# To-Do

A small to-do list for Windows that stays on top of your other apps and folds away when you don't need it.

| Open | Settings |
|---|---|
| ![The task list](docs/open.png) | ![The settings](docs/settings.png) |

## Install

1. Download **Todo.exe** from the [latest release](../../releases/latest).
2. Move it to a folder where it will stay, such as `Documents\To-Do`.
3. Double-click it.

There is nothing else to install. It needs 64-bit Windows 10 or 11.

> **"Windows protected your PC"?** The app isn't signed, so Windows may warn you the first time. Click **More info**, then **Run anyway**. If you'd rather not, [build it yourself](#build-it-yourself).

## Features

- **Always on top**, and folds down to a small bar that shows your next task
- **Auto-fold**: opens when you hover over it, folds when you leave
- **Hold**: pause a task that is waiting on something
- **Edit and reorder**: double-click to edit, drag to move
- **Spell check** with one-key fixing
- **Opacity** slider and 6 colors
- **Start with Windows**
- Saves on its own after every change

## Keys

| Key | What it does |
|---|---|
| `Ctrl + Alt + T` | Fold or unfold, from any app |
| `Enter` | Add the task |
| `Tab` | Fix all typos in the box |
| `Ctrl + Z` | Undo the fix |
| Right-click a red word | Pick a fix, add the word to your dictionary, or ignore it |

Spell check works in English and Arabic. It uses the Windows spell checker, so the language has to be installed in **Settings > Time & language > Language & region**.

## Your data

Everything stays on your PC, in `%APPDATA%\TodoOverlay`. The app doesn't go online.

| File | What's in it |
|---|---|
| `tasks.txt` | Your tasks |
| `settings.txt` | Your settings |
| `words.lex` | Words you added to the dictionary |
| `app.log` | What the app did and when, useful if something goes wrong |

To remove the app, turn off **Start with Windows**, close it, then delete `Todo.exe` and that folder.

## Build it yourself

You don't need Visual Studio. The build uses the C# compiler that comes with Windows. Close the app first, then run this in the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

| File | What it is |
|---|---|
| `Todo.cs` | The app |
| `ui.xaml` | The look |
| `build.ps1` | Builds `Todo.exe` |
| `make-icon.ps1` | Draws the icon |
