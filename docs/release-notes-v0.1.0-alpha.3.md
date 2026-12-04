## Windows video editor and sign-in preference

Extract the entire Windows ZIP. Close older copies and run Zapture.exe once from its permanent folder. Start with Windows defaults to enabled, including upgrades from versions that did not store this preference. Turn it off in Settings or the tray menu. This opens the app at sign-in without recording.

### Edit a video

1. Choose **Video editor** from the bar or tray menu. Add one or more videos. H.264 MP4 is recommended. Other formats depend on installed Windows codecs.
2. Move the playhead and use **Set start** and **Set end** to keep a range. **Reset trim** restores the full source for the selected entry.
3. To remove the middle, split at both ends of the unwanted section, select that section and choose **Remove**.
4. Arrange clips with **Up** and **Down**. Each clip has its own volume (0–100%) and mute setting. Play continues into the next clip.
5. Export the sequence to a new 720p or 1080p MP4. The first clip determines portrait or landscape orientation. Keep originals available until export finishes. Closing the editor discards the editing session. There is no saved project or undo history.

Editing is local and Windows-only. Keep both executables together. Windows N requires the Media Feature Pack. Building the Windows package requires the .NET 8 SDK alongside Rust. The published editor includes its runtime.
