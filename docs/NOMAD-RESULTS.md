# Nomad bounded session — 13 December 2026

This is a partial real-camera acceptance record for the Windows prototype on the
S7 Pro Max firmware baseline `20.8.6.1.20261119.G`. It is not a public-release
approval or a promise of support/compatibility. Private identity fields, raw logs
and camera media are deliberately excluded from this source package.

The camera Wi-Fi supplied a host address on `192.168.0.0/24` with camera gateway
`192.168.0.1`. The Nomad launchers explicitly use that address; no automatic
network switching or host/camera network configuration was performed.

Identity, status, modes, active settings/options and paginated native catalog
reads succeeded. One normal photo was confirmed and its temporary mode restored.
One ordinary video was acquired; its retrieved MP4 metadata reports 5.48 seconds
at 3840x2160. Original downloads, lengths and local SHA256 checks succeeded.
Playback and photographic quality are not established by those checks.

Video gyro-sidecar requests returned HTTP500 for HEAD and GET, for both existing
filename-case aliases. Gyro EIS readback was OFF. Sidecar presence remains
unknown; server failure was never reclassified as absent/404. A direct SD-card
inspection would be needed to resolve availability if required.

Focused source fixes separate confirmed acquisition from optional companion
verification, preserve downloaded originals, allow safe temporary-mode
restoration, and report optional lookup errors as warnings with the HTTP details
retained. Actual file-transfer/hash/state failures remain errors. A bounded
same-file GET-header fallback and independent case-alias lookup were tested;
the camera still rejected the actual sidecar URLs.

Recovery confirmed idle/stable media, retrieved and hash-verified the originals,
restored the prior Timelapse Video mode and resolved the old acquisition review
lock without another capture. The final recovery run completed with **zero
failures and one optional-companion warning**, with one attempt per download
and final idle/prior-mode readback passing. The owner reported that this seemed
good and requested replacement of the existing private OneDrive source ZIP.

The final source suite passed **21 groups and 121 assertions**, including native
Windows UI checks with a synthetic camera. Actual packaged-CLI loopback checks
also verified warning visibility, successful original retrieval without duplicate
downloads, fallback/case handling and unchanged hard-error handling. See
[test results](TEST-RESULTS.md).

Full GUI real-camera acceptance, live preview scene changes/staleness,
preview/record coexistence, playback, setting-dependency checks, remaining timed
routes and interruption/cancellation checks remain pending under
[the bounded checklist](ACCEPTANCE.md). No additional captures, protocol
rediscovery, firmware changes or public publication were performed to close
these gaps.
