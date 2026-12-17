# XTU Remote

## Overview

Originally, I wanted to see whether I could control the XTU S7 Pro Max from a Raspberry Pi Zero. Plugging it in as a USB webcam was rather limiting, so I started looking at what the camera could do over Wi-Fi. I discovered that I could control its native acquisition modes directly without the manufacturer's phone app.

XTU Remote is the little Windows application that came out of that investigation. It has a graphical interface and a command-line interface built on the same HTTP client. The camera records its own photos and video to the SD card, rather than the application recording the low-resolution live preview.

I wanted the camera to be useful as a camera, not simply a webcam. Being able to access its native modes, read settings back and retrieve original files makes it rather more useful for experimenting with photography.

This is an unofficial, as-is research prototype. It has been investigated on the XTU S7 Pro Max running firmware 20.8.6.1.20261119.G. The CLI was used to collect evidence for the camera investigation. The GUI was intended for my own testing but hasn't been fully exercised on the camera. There is no published portable binary or commitment to ongoing support.

## Key features

- Direct local Wi-Fi control without the official phone app or a proprietary SDK.
- Windows Forms GUI and command-line interface using the same camera client.
- Native photographic, video and timelapse controls, including reading back accepted settings.
- Original JPEG, DNG and video retrieval, with companion file discovery and local SHA-256 checksums.
- Optional RTSP live preview using an externally installed FFmpeg executable.
