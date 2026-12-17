# XTU Remote

## Overview

XTU Remote started with a fairly simple idea: I wanted to see whether I could control my XTU S7 Pro Max using a Raspberry Pi Zero. After finding the USB webcam functionality rather limiting, I started exploring what the camera could do over Wi-Fi without the manufacturer's phone app.

The result was a small Windows application with a graphical interface and a CLI, allowing me to change settings, control recordings and retrieve the original media directly from the camera.

I ended up using the CLI to automate much of the testing for my [Beyond the Webcam](https://awoo.ltd/workshop/xtu-s7-pro-max-connectivity/) review. The GUI, somewhat ironically, never saw much use. It's there if anyone finds it useful, although it hasn't received the same level of testing.

## Key features

- Direct camera control over Wi-Fi, without the manufacturer's phone app.
- Remote access to camera settings, battery status and storage information.
- Control over native photography, RAW capture, long exposures, video and timelapse modes.
- Retrieval of original media, including accompanying RAW files and gyro data.
- Optional live preview over RTSP using FFmpeg.
- Command-line interface for scripting and automating camera operations.
