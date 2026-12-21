# Share mouse input

Open **Mouse Sharing**, check the characters that should send and receive input, and turn on **Enable mouse sharing**. Mouse sharing is off by default. It uses the existing sender connection and requires Screen Detection and at least two connected characters. Its character selection is independent of Key Pass-through and applies across personas.

Left/right clicks and held drags in the active included EQ window are mirrored to the other included windows. **Show a cursor in receiving windows** displays the position acknowledged by each receiver. Your desktop cursor and foreground window stay on the source. The click used to activate a new source is not shared.

**Ctrl+Alt+F11** stops mouse sharing and saves it as disabled. The stop key also works outside EQ. If another application already owns that shortcut, Team Bar leaves mouse sharing off and shows the registration error. Close the isolated mouse tester before using this feature.

Positions scale proportionally between the actual game client areas. Arrange equivalent UI positions yourself. Relative camera movement follows mouse-device movement; different in-game sensitivities can produce different results. Mouse wheel and middle/side buttons are not shared. Scaled screen-preview thumbnails are not mouse-sharing sources; use an actual EQ window.

Changing focus, moving/resizing/minimizing a game window, or losing its sender connection ends the current gesture. Release held buttons before starting again. Team Bar resumes when the saved included characters reconnect. A missing release, stale queue or expired input heartbeat cancels delivery instead of replaying old presses later.

Mouse sharing is independent of keyboard pass-through. It shares clicks in game UI and chat areas as well as gameplay. Turn it off when you want to interact with only one character. The enabled setting, cursor preference and character choices are remembered for the next Team Bar launch.

Local session logs include mouse delivery, queue and cancellation counters. They do not include mouse-coordinate paths or keyboard text.
