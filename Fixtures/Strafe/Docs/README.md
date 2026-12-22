# Side step · lab.strafe v1

Prebuilt fixture for Windows x64, mod API 1. The inputs are the game's Strafe.txt (the Addressable text asset) and strafe.logic (the bounded movement program). It uses input.q and movement.impulse. It replaces nothing and saves no gameplay state.

The runtime forwards individual Q presses to a separate interpreter. An accepted press requests a rightward impulse of 10 with decay 28. Disable terminates the interpreter, clears pending input and removes residual motion. Press Q before, after and again after disabling. Only the middle press should move the player. Gameplay verification is pending.
