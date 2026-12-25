# Highguard Connect

Windows app for playing Highguard on a friend's server.

[Download HighguardConnect.exe](https://github.com/danoka29/HighguardConnect/releases/latest/download/HighguardConnect.exe)

1. Install Steam and Highguard, and sign in to Steam.
2. Install [Tailscale](https://tailscale.com/download) and accept your friend's invite link.
3. Open the app, press **Set up**, then **Play**.

What it changes on your PC:

- two lines in the Windows hosts file, so the game finds your friend's server
- your friend's certificate is trusted, only for those two addresses
- with voice chat on, the same for `unity.vivox.com` while the game runs

**Remove setup** undoes all of it. Your game files are not touched. The app sends your Steam name and ID to your friend's server and nothing else.

Windows warns about the exe because it isn't signed: More info > Run anyway. GitHub builds it from the code here.

Not affiliated with the developers of Highguard.
