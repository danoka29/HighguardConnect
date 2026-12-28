# Highguard Connect

App for joining a private Highguard server.

**Join the [Discord](https://discord.gg/E5eXUgDgq) first.** Matches are organized there, and it's hard to play without it.

[Download HighguardConnect.exe](https://github.com/danoka29/HighguardConnect/releases/latest/download/HighguardConnect.exe)

[Demo video](https://youtu.be/K0HvtUF_Jbc)

1. Install Steam and Highguard, and sign in to Steam.
2. Open the app, press **Set up**, then **Play**.

What it changes on your PC:

- two lines in the Windows hosts file, so the game finds the server
- the server's certificate is trusted, only for those two addresses
- with voice chat on, the same for `unity.vivox.com` while the game runs

**Remove setup** undoes all of it. Your game files are not touched. The app sends your Steam name and ID to the server, with a random ID it made for you, and nothing else. That ID is your account: it is also kept in `%LOCALAPPDATA%\HighguardConnect`, so your progress stays if you move the app or download it again. It updates itself from this page when it opens, and GitHub builds it from the code here.

Not affiliated with Wildlight Entertainment, the developers of Highguard.
