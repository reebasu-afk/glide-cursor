![Your cursor glides. GlideType makes typing smooth on Windows 11.](docs/glide-ad.gif)

# GlideType

GlideType gives Windows a text cursor that slides along with your letters instead of jumping between them. It works in the apps you already use, and you can tune how it feels. It was called Glide until version 1.1.0.

**[Download GlideType](../../releases/latest)** (get `GlideTypeSetup.exe`)

It installs for your Windows account only, so you don't need an administrator password. To update, run the newer version over the old one; it keeps your settings. To remove it, go to **Settings > Apps > Installed apps**.

> **Windows may show "Windows protected your PC".** GlideType isn't code-signed, so Windows doesn't recognize the publisher. If you're happy to run it, choose **More info > Run anyway**. You can also read the code here and [build it yourself](#build-it-yourself).

## Make it yours

<img src="docs/panel.png" width="372" alt="The GlideType panel, with an on/off switch, a switch for the current app, and choices for speed, color and width">

Click the three blue lines by the clock. They may be behind the **^** arrow. From there you can turn GlideType off in one app, or change its speed, color and width.

**All settings** lets you set speed and stretch exactly and try them as you type.

<img src="docs/settings.png" width="720" alt="The All settings window, with a pad for speed and stretch, a frame-by-frame picture of one jump, and a box to type in">

## Updates

Once a day, GlideType checks this page for a newer version. If there is one, its panel shows a link to the download. GlideType never downloads or installs anything by itself. To stop the daily check, turn off **All settings > Check for updates daily**.

## Where it works

GlideType is tested on Windows 11 with Microsoft Edge, Notepad, Windows Terminal, Discord and standard Windows text boxes. Many other apps should work too. Windows 10 version 2004 or later may work, but hasn't been tested.

Some places keep their normal cursor:

- The Start menu, taskbar search, and the sign-in and permission screens.
- Games and editors that draw their own cursor without telling Windows where it is.
- Programs running as administrator, unless you choose **All settings > Restart as administrator**.

## Recordings and screen sharing

On Windows 11, GlideType hides its cursor from recordings, screen shares and screenshots, so viewers see the normal one. To show it, turn on **All settings > Show in recordings**.

## Privacy

- GlideType doesn't record what you type.
- The only thing it does online is check GitHub for a newer version. It sends nothing about you or your typing, but GitHub can see your IP address, as with any website visit. You can turn the daily check off.
- To draw the cursor, it asks Windows where the text cursor is and reads the pixels around it. In Discord, it reads the text box you're typing in. Those pixels stay in memory and are never saved.
- It adds nothing to your other apps.

## If it doesn't work

Type in Notepad and in the app with the problem, then choose **All settings > Make a report**. A text file opens with your Windows version, screens, settings, app names and any errors, but never what you typed. Read it through, then paste it into a [new issue](../../issues/new).

## Build it yourself

You don't need to install any tools, because GlideType uses the C# compiler that comes with Windows. In the project folder, run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This makes `GlideTypeSetup.exe`, with GlideType inside it. To install without a window, run `GlideTypeSetup.exe --silent`.

| Folder | What's in it |
|---|---|
| `src` | GlideType: finding the cursor, drawing it, and the settings |
| `setup` | The installer |
| `shared` | The look they share |

## License

[MIT](LICENSE)
