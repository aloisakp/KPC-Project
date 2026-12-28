# KPC Launcher 0.8.5

- **Switch between the normal and the test server.** Accounts with a permanent tester code now see `Server: Normal | Test` in the launcher, so a separately started test launcher is no longer needed. One click restarts the launcher on the other server, and it remembers the choice. Everyone else sees no change. The test server checks the code itself.
- Each server keeps its own Steam sign-in, so the first switch asks for one confirmation in the browser. The game files are shared and are not downloaded again.
- **Fixed (Windows): the launcher could stay on its last status after the game had ended**, when another program from that session was still running.
- **Cancel during Play (Windows)** first lets the game session close properly, so the next Play is not refused.

Separate Windows and Linux installers, SHA-256 checksums, and build provenance are included. Install the update in your existing launcher location.
