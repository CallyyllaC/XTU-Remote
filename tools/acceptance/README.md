# Offline acceptance tools

The portable build copies these PowerShell scripts and Windows launchers beside
the GUI/CLI executables. For an existing portable package, copy the `.ps1` and
`.cmd` files from this directory beside `XtuRemote.Cli.exe`.

Join camera Wi-Fi manually before running a launcher. The Nomad launchers use
the observed camera gateway `192.168.0.1`; direct PowerShell calls accept an
explicit `-Address`. No network switching or internet access is required.

`Run Camera Acceptance.cmd` takes one photo and five-second video only for a
fresh session. `Restore Camera Mode.cmd` never triggers a capture; it inspects
the incomplete session and can restore its saved prior mode after safe readback.
Optional companion lookup failures remain visible as warnings after a verified
original succeeds. Actual transfer/hash/state failures remain errors.

Synthetic tests create only local fake evidence and contact only loopback.
Private camera logs, state, media and machine-specific test artifacts are not
included in the source package. Read `docs/AUTOMATED-ACCEPTANCE.md` and the bounded
hardware checklist before real-camera work. No public release is authorised.
