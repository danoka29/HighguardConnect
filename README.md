# Highguard Connect

Windows app for joining a privately hosted Highguard server.

[Download HighguardConnect.exe](https://github.com/danoka29/HighguardConnect/releases/latest/download/HighguardConnect.exe)

[Demo video](https://youtu.be/K0HvtUF_Jbc)

1. Install Steam and Highguard, and sign in to Steam.
2. Install [Tailscale](https://tailscale.com/download) and accept the host's invite link.
3. Open the app, press **Set up**, then **Play**.

What it changes on your PC:

- two lines in the Windows hosts file, so the game finds the host's server
- the host's certificate is trusted, only for those two addresses
- with voice chat on, the same for `unity.vivox.com` while the game runs

**Remove setup** undoes all of it. Your game files are not touched. The app sends your Steam name and ID to the host's server and nothing else. It updates itself from this page when it opens.

Windows warns about the exe because it isn't signed: More info > Run anyway. GitHub builds it from the code here.

Questions, or looking for players? [Discord](https://discord.gg/E5eXUgDgq)

Not affiliated with the developers of Highguard.
