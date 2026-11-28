using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Rewired;
using UnityEngine;

namespace CoopHead.Plugin.Session
{
    /// <summary>
    /// Single-PC two-window testing (scripts\windows\twin-test.ps1 or scripts/macos/dev.sh twin). Only active when the game is started with
    /// --coop-role=host|guest. It keeps both windows simulating while unfocused, pins each window to its
    /// half of the screen, and splits devices between the two instances:
    ///   --coop-input=gamepad   : this instance only reads controllers (no keyboard/mouse)
    ///   --coop-input=keyboard  : this instance only reads keyboard/mouse (no controllers)
    ///   --coop-window=x,y,w,h  : borderless window position/size in physical pixels
    /// </summary>
    public sealed class LocalTestHarness : MonoBehaviour
    {
        public enum DeviceMode
        {
            Default,
            Gamepad,
            Keyboard
        }

        public static bool IsLocalTest { get; private set; }
        public static DeviceMode InputMode { get; private set; } = DeviceMode.Default;

        private bool _hasWindowRect;
        private int _winX, _winY, _winW, _winH;
        private float _nextWindowCheck;
        private float _windowPinUntil;
        private float _nextInputEnforce;
        private bool _rewiredConfigured;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private IntPtr _hwnd;

        /// <summary>Process.MainWindowHandle is not implemented in Unity's Mono, so find our window by pid.</summary>
        private static IntPtr FindOwnWindow()
        {
            uint pid = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (IsWindowVisible(h) && GetWindowThreadProcessId(h, out uint owner) != 0 && owner == pid)
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        /// <summary>Parses the command line; call before patches run so input patches see the mode.</summary>
        public static void ParseArgs()
        {
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith("--coop-role=", StringComparison.OrdinalIgnoreCase))
                {
                    IsLocalTest = true;
                }
                else if (arg.StartsWith("--coop-input=", StringComparison.OrdinalIgnoreCase))
                {
                    string v = arg.Substring("--coop-input=".Length).Trim().ToLowerInvariant();
                    InputMode = v == "gamepad" ? DeviceMode.Gamepad : v == "keyboard" ? DeviceMode.Keyboard : DeviceMode.Default;
                }
            }
        }

        private void Awake()
        {
            if (!IsLocalTest)
            {
                enabled = false;
                return;
            }

            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith("--coop-window=", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = arg.Substring("--coop-window=".Length).Split(',');
                    if (parts.Length == 4
                        && int.TryParse(parts[0], out _winX) && int.TryParse(parts[1], out _winY)
                        && int.TryParse(parts[2], out _winW) && int.TryParse(parts[3], out _winH)
                        && _winW > 0 && _winH > 0)
                    {
                        _hasWindowRect = true;
                    }
                }
            }

            // Pin the window for the first seconds: the game applies its own saved resolution after boot.
            _windowPinUntil = Time.realtimeSinceStartup + 25f;
            Application.runInBackground = true;
            CoopSessionManager.Instance?.Log?.LogInfo(
                "Local twin test: input=" + InputMode + (_hasWindowRect ? $", window={_winX},{_winY} {_winW}x{_winH}" : string.Empty));
        }

        private void Update()
        {
            // Keep simulating (animations, netcode) while the other window has focus.
            if (!Application.runInBackground)
            {
                Application.runInBackground = true;
            }

            if (ReInput.isReady)
            {
                if (!_rewiredConfigured)
                {
                    ConfigureRewired();
                }
                if (Time.realtimeSinceStartup >= _nextInputEnforce)
                {
                    _nextInputEnforce = Time.realtimeSinceStartup + 0.25f;
                    EnforceDevices();
                }
            }

            if (_hasWindowRect && Time.realtimeSinceStartup >= _nextWindowCheck)
            {
                _nextWindowCheck = Time.realtimeSinceStartup + 1f;
                PinWindow(Time.realtimeSinceStartup < _windowPinUntil);
            }
        }

        private void ConfigureRewired()
        {
            _rewiredConfigured = true;
            try
            {
                // Controllers must keep driving the left window while the keyboard window has focus.
                ReInput.configuration.ignoreInputWhenAppNotInFocus = false;
                if (InputMode == DeviceMode.Keyboard)
                {
                    ReInput.configuration.autoAssignJoysticks = false;
                }
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Local twin test: Rewired config failed: " + ex.Message);
            }
        }

        private static void EnforceDevices()
        {
            Rewired.Player p0 = ReInput.players.GetPlayer(0);
            if (p0 == null)
            {
                return;
            }

            if (InputMode == DeviceMode.Gamepad)
            {
                foreach (Rewired.Player p in ReInput.players.AllPlayers)
                {
                    if (p.controllers.hasKeyboard) p.controllers.hasKeyboard = false;
                    if (p.controllers.hasMouse) p.controllers.hasMouse = false;
                }
                foreach (Joystick j in ReInput.controllers.Joysticks)
                {
                    if (!p0.controllers.ContainsController(j))
                    {
                        p0.controllers.AddController(j, true);
                    }
                }
            }
            else if (InputMode == DeviceMode.Keyboard)
            {
                foreach (Rewired.Player p in ReInput.players.AllPlayers)
                {
                    if (p.controllers.joystickCount > 0)
                    {
                        p.controllers.ClearControllersOfType(ControllerType.Joystick);
                    }
                }
                if (!p0.controllers.hasKeyboard) p0.controllers.hasKeyboard = true;
                if (!p0.controllers.hasMouse) p0.controllers.hasMouse = true;
            }
        }

        private void PinWindow(bool enforceSize)
        {
            try
            {
                if (enforceSize && (Screen.fullScreen || Screen.width != _winW || Screen.height != _winH))
                {
                    Screen.SetResolution(_winW, _winH, false);
                }

                if (_hwnd == IntPtr.Zero)
                {
                    _hwnd = FindOwnWindow();
                }
                IntPtr hwnd = _hwnd;
                if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out Rect r))
                {
                    return;
                }
                if (r.Left != _winX || r.Top != _winY)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, _winX, _winY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Local twin test: window pin failed: " + ex.Message);
                _hasWindowRect = false;
            }
        }
    }
}
