# Sheaf 1.2.3

A fix for saving in 1.2.2. If you use 1.2.2, update to this one.

## Fixed

- **Notebooks and PDFs saved over themselves again.** In 1.2.2, a file you opened could fail to save with "Windows didn't let Sheaf write in this folder", and autosave kept failing the same way. To show the first page sooner, 1.2.2 read it straight from the file while the file opened, and kept that file open until the tab closed, so Windows refused to replace it. Pages now come from Sheaf's own working copy once the file is open, and the file itself is let go of.
- **No more `.saving` files left next to your notebooks.** A save that couldn't finish now removes the copy it made beside the file.

If a file of yours didn't save in 1.2.2, open it in 1.2.3 and check it has your latest changes.

## Download

- **`Sheaf-win-x64.zip`** for most PCs (64-bit Intel or AMD).
- **`Sheaf-win-arm64.zip`** for Windows on ARM.
- **`Sheaf-win-x86.zip`** for 32-bit Windows 10.

Unzip it anywhere and run `Sheaf.exe`, replacing 1.2.2. Your settings, notebooks and recent files stay as they are.
