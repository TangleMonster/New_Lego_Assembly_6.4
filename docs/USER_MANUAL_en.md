# LEGO AR Assembly Assistant · User Manual

> Required hardware: Meta Quest 3 headset + one server PC (Windows or Mac)
> This manual is written for everyday users, in the order you will actually use the system: start up → position the model → build step by step.

---

## 1. What Is This System?

With the Quest 3 headset on, you will see a **virtual LEGO model** overlaid on your real desk, right next to the physical bricks. The system will:

- Show, step by step, **where each brick flies in from and where it attaches** (with animation);
- Use **highlight outlines** to mark the current brick and its target position;
- Let an AI vision model **check whether your build is correct**;
- Answer your questions at any time via **voice** or **text chat**.

Two models are supported: the **easy car (60399)** and the **hard car (77243)**. You can switch between them at any time.

---

## 2. Before You Start

### 2.1 Hardware & Environment

| Item | Requirement |
|---|---|
| Headset | Meta Quest 3 |
| PC | On the **same Wi-Fi network** as the headset (LAN) |
| Desk | A flat desk with the **ArUco marker board** (4 black-and-white square codes) placed on it |
| Lighting | Bright, even lighting; avoid glare on or occlusion of the marker codes |

> ⚠️ If **two sets** of this system are used in the same room, connect each pair to a **different Wi-Fi network**, otherwise a headset may connect to the wrong server.

### 2.2 Start the Server (PC side)

1. Open the server package folder;
2. **Windows**: double-click `start_server.bat`. **Mac**: double-click `start_server.command` (the first run may ask for your system password once, to allow network access);
3. Wait until the window shows the server is running (listening on port 8000). **Keep this window open for the entire session.**

### 2.3 Start the Headset App

1. Put on the Quest 3 and launch the app from your library;
2. The app **automatically discovers the server** on the local network — no IP address to type;
3. Once connected, you will see the virtual model and the operation panels.

---

## 3. Positioning the Model (Anchoring It to Your Desk)

The virtual model is anchored using the ArUco marker board on the desk. Two positioning modes are available:

- **Normal mode (default)**: the app detects the markers **once** and freezes the model in place. The model does not follow the board afterwards, which keeps the frame rate smooth. Best when the board stays put.
- **Real-time mode**: the model **continuously follows** the marker board. Use this if you need to move the board around; it costs a bit more performance.

**How to operate:**

- Short-press the **Recenter** button on the control panel → run positioning once again;
- **Long-press Recenter** → toggle between Normal and Real-time mode.

**If positioning looks off:**

- Make sure all 4 marker codes are inside the headset camera's view and not covered by hands or bricks;
- Look straight down at the board and press Recenter again;
- You can also **grab the virtual model directly** with your hand to fine-tune it (grabbing detaches it from the board for free placement; press Recenter to snap it back).

---

## 4. Building, Step by Step

### 4.1 Step Navigation (Turning Pages)

For each step the system plays a "brick flies into place" animation and highlights the current brick. There are three ways to navigate — use whichever you like:

| Method | Next step | Previous step |
|---|---|---|
| **Hand gesture (default)** | Swipe left | Swipe right |
| **Controller** | Push thumbstick left | Push thumbstick right |
| **Panel buttons** | Arrow buttons on the control panel | Same |

- On the hard model, some steps contain **sub-steps** (build a small sub-assembly first, then attach it to the car). Navigation pauses at each sub-step — just follow the animation;
- Before some steps, the model automatically rotates to a **45° three-quarter view** so you can see the attachment point clearly. If you are holding the model with your hand at that moment, the auto-rotation yields to you.

### 4.2 Finding the Right Brick

- **Piece Tray**: the bricks needed for the current step are laid out in a tray, with the current one highlighted. The tray can be **minimized** with a button and auto-expands when a new step begins;
- **Piece Popup**: each new step automatically pops up an enlarged preview of the first brick — you can **grab and rotate it** to inspect;
- Every virtual brick can display an **ID number** matching the printed instruction booklet, for easy cross-reference.

### 4.3 Replaying the Animation

Missed where the brick goes? Press the **Replay** button on the control panel to replay the most recent fly-in animation.

### 4.4 Exploded View

To see the model's internal structure:

- Press the **X button** on the control panel, or
- **Make a fist** = expand the exploded view; **open your palm** = collapse it.

---

## 5. Build Verification (Verify)

After finishing a step, you can ask the AI to check your work:

1. Press the **Verify** button on the chat panel, or use the gesture to enter verification;
2. A **viewfinder frame** appears — aim it at your physical build;
3. **Hold your head steady for 1–2 seconds**; the system automatically takes a photo and sends it to the AI;
4. Wait a moment (the chat panel shows "Thinking…"), and the AI will tell you whether the build is correct and what, if anything, is wrong.

> 💡 For best results, keep both your physical model and the marker board clearly visible in the frame.
> 💡 The chat panel shows the cropped image the AI actually "sees", so you can confirm what was captured.

---

## 6. Voice Assistant

You can simply **ask out loud** — no need to take the headset off to type:

1. Press the **microphone button** on the chat panel (the button pulses red and the assistant orb shows a waveform, meaning it is recording);
2. Say your question, e.g. "Where does this piece go?" or "What's the next step?";
3. A **wake word** is also supported: start your sentence with "**Lego**" to trigger a command without pressing any button;
4. After the AI answers, it stays awake for about 12 seconds so you can ask a follow-up directly.

You can also type questions in the chat panel (tapping the input field brings up the system keyboard).

---

## 7. Gesture Cheat Sheet

| Gesture | Action |
|---|---|
| Swipe left / right | Next step / previous step |
| Fist (hold) | Expand exploded view; in screenshot mode = enter screenshot mode |
| Open palm | Collapse exploded view |
| Pinch-grab a virtual brick / the model | Pick it up to inspect or move |
| Thumb tap (inside screenshot mode) | Trigger a verification capture |

Controller users: **thumbstick left/right** = navigate steps, **A button** = screenshot, **left menu button** = debug panel.

---

## 8. Switching Models (Easy Car ↔ Hard Car)

Select the model on the control panel. After switching, the piece tray, fly-in animations, step instructions, and ID numbers **all switch automatically** — nothing else to do.

---

## 9. Troubleshooting

| Symptom | Likely cause & fix |
|---|---|
| Headset cannot connect to the server | Make sure PC and headset are on the **same Wi-Fi**; make sure the server window is still open; on Mac, enter your password when prompted on first run to allow the firewall exception |
| Virtual model drifts away / sinks below the desk | Markers occluded or not detected → face the marker board and press **Recenter** |
| Model position is slightly off | Press Recenter again, or grab the model by hand to fine-tune |
| Verify never returns a result | A 2-minute timeout guard recovers automatically; just try again |
| Voice does not respond | Confirm the mic button pulses red after pressing; move closer to the microphone and reduce background noise |
| Blurry or stuttering image | Restart the app; make sure marker detection is healthy (Real-time positioning mode costs more performance — switch back to Normal mode) |
| Grabbing a virtual model accidentally triggers near physical bricks | Grab detection is tuned, but use a clear, deliberate **pinch** aimed at the virtual object |

---

## 10. Finishing Up

1. Take off the headset and exit the app;
2. Close the server window on the PC. That's it.

Happy building! 🧱
