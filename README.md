# Uproot

A portable uninstaller and storage helper for Windows, by **Prajwal Khante**.

One small `.exe`, nothing to install. Put it in any folder, including on a USB stick, and run it.

## Download

- **[Download Uproot.exe](https://github.com/LoneWulfs/Uproot/releases/latest/download/Uproot.exe)** (latest version, runs directly)
- [Download the portable zip](https://github.com/LoneWulfs/Uproot/releases/download/v1.2.0/Uproot-1.2.0-portable.zip) (version 1.2.0)
- [All releases](https://github.com/LoneWulfs/Uproot/releases)

## What it does

- **Checkup:** one page with the most useful fixes for memory, storage, startup, updates and restarts.
- **Programs:** uninstall one or several programs, then review the files, shortcuts and registry entries they left behind.
- **Show files:** see the folders, largest files, shortcuts, registry entries and services attached to a program.
- **Free up space:** find caches, old project packages, AI models and large files, sorted by what is safe to clear.
- **Memory:** see what is running and how much memory it holds, get advice on what to close, and spot programs that look suspicious.
- **Startup:** see what starts with Windows, what each item is and how much memory it holds, and turn items off or back on.
- **Get apps:** suggestions for free apps you don't have, plus search and install through winget.
- **Force uninstall:** remove programs whose own uninstaller is broken.
- **More tools:** Windows apps, browser extensions, software updates, software health, app permissions, install monitor, file shredder and history.

## Safety

- You review the list before leftovers are removed. Uncertain matches, browser profiles and game saves are never ticked for you.
- Leftover files go to the Recycle Bin. Registry entries, services and scheduled tasks are backed up first.
- Windows folders and your personal folders themselves are protected.
- Caches, project packages, Ollama models and shredded files are deleted permanently. Uproot asks first.

- Uproot won't close Windows processes, background services, Docker, virtual machines or databases. Programs with open windows are asked to close first, so they can offer to save.
- Turning off a startup item uses the same setting as Task Manager. Nothing is deleted, and you can turn it back on.
- "Suspicious" is a warning based on a program's name, location and signature. It isn't a virus scan and can be wrong in both directions. **Scan file** checks a file with Microsoft Defender.

## Requirements

64-bit Windows 10 or 11 with .NET Framework 4.8, which Windows 11 and current Windows 10 already include. Updates and app installs need winget. System-wide leftovers and restore points need **Restart as administrator**.

The app isn't code-signed, so Windows SmartScreen may show a warning the first time.

## Portable data

History, monitor logs and backups are kept in an `Uproot Data` folder beside the `.exe`. If that location is read-only, `%LOCALAPPDATA%\Uproot` is used instead. To remove Uproot, delete its folder.

## Status

This is version 1.2.0. Uninstalling, leftover removal, registry restore and shredding were tested with a dummy program. Force uninstall, quiet and `.msi` uninstalls, Windows app removal, installs and updates, clearing files with Free up space, switching scheduled tasks on the Startup page, and administrator-only actions have not been tested end to end yet.

## Build

No SDK is needed. The build uses the C# compiler that comes with Windows:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # Uproot.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Package   # release zip in dist
powershell -ExecutionPolicy Bypass -File build.ps1 -Tests     # test runner
```

`tests\Tests.exe unit`, `guards` and `audit` don't touch your programs. `e2e` creates and removes a dummy program under your user account.

Copyright © 2026 Prajwal Khante
