# Blabberflow for Windows

Experimental Windows 10/11 desktop preview for x64. No account or API key is required. It uses the Windows desktop speech recognizer. It does not save your audio or transcript, and it does not send either to a Blabberflow service.

**Testing status:** The build, UI, text insertion and WAV transcription passed on a Windows runner. Live microphone dictation has not yet been verified on a Windows PC.

## Start here

1. Extract the ZIP to a local folder and open **Blabberflow.exe**. This preview is unsigned. Review the source and published SHA-256 before deciding whether you trust the download. Do not turn off Windows security protections.
2. In Windows Settings, allow **Microphone access** and **Let desktop apps access your microphone**. Select a working default input device and install a compatible Windows desktop speech language. The app only lists languages available to the desktop recognizer.
3. Open Blabberflow, click **Start**, speak, then click **Finish**. The level bar should move while speaking and the transcript should appear. **Copy text** copies the result.
4. For hands-free insertion, keep Blabberflow open, click an editable field in another app, hold **Ctrl + Shift + Space**, speak, and release Space. Release the remaining modifiers to allow paste. If no safe destination is detected or focus changes, paste manually using the transcript shown in Blabberflow.

Use Start/Finish if another app has reserved the shortcut. Password fields are skipped. Automatic paste depends on accessibility support, focus, and Windows privilege boundaries. The app does not try to paste into elevated applications. Dictation is capped at 55 seconds. Mac-specific features such as vocabulary and history are not in this Windows preview.

## Build and test

Requires Visual Studio 2022 Build Tools and the .NET Framework 4.8 targeting pack. From the repository:

```powershell
$exe = & ./windows/build.ps1
Start-Process -FilePath $exe -ArgumentList '--verify verification.txt' -Wait -PassThru
Get-Content verification.txt
```

The verification command drives the desktop UI, verifies clipboard copy, tries insertion into a separate Windows editor, and tests speech recognition with a WAV fixture, records a screenshot, and attempts to open the default microphone if Windows exposes a recording device. A successful WAV test does not prove a live microphone works.

For a live test, open Notepad and the app on a Windows PC. First check the level, Start/Finish/Cancel, and the transcript in the app. Then try the hold shortcut in Notepad and verify the words landed once. Switch focus during a second recording and verify nothing is pasted into the new field.
