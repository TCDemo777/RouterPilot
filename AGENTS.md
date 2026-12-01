# Repository instructions

## Development build and runtime validation

- Never validate development changes against the installed executable under C:\Program Files\RouterPilot.
- Before launching a development build, inspect all running RouterPilot.exe processes with:

    Get-CimInstance Win32_Process -Filter "name = 'RouterPilot.exe'" |
        Select-Object ProcessId, ExecutablePath, CommandLine

- If an installed RouterPilot process is running, close it through its normal application UI and confirm no RouterPilot process remains before launching a development build. RouterPilot uses a shared Local\RouterPilot.SingleInstance mutex; a second executable can activate the existing process and exit.
- Build Debug into a clearly identified development directory:

    dotnet build .\RouterPilot\RouterPilot.csproj -c Debug --no-restore -v:minimal -p:OutDir=bin\DevelopmentValidation\

- Launch the absolute path of that build:

    $devExe = (Resolve-Path .\RouterPilot\bin\DevelopmentValidation\RouterPilot.exe).Path
    Start-Process -FilePath $devExe

- Before runtime inspection or screenshots, verify the visible process ExecutablePath equals $devExe. A successful build or a window titled RouterPilot is not sufficient. If the process path differs, stop and correct the launch procedure before validating.
