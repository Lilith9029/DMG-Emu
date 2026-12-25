using SDL2;
using System.Runtime.InteropServices;

public class RendererDMG
{
    private IntPtr _window;
    private IntPtr _renderer;
    private IntPtr _texture;
    private IntPtr _controller = IntPtr.Zero;

    // UI
    private const int Border = 12;
    private const int DockHeight = 24;
    private const int HoverZone = 10;
    private const uint HideDelayMs = 380;
    private const float ShowDurationMs = 200f;
    private const float HideDurationMs = 180f;
    private const float CaptionHoverFadeMs = 110f;
    private const float DockInteractiveThreshold = 0.35f;
    private const byte FrameR = 110, FrameG = 24, FrameB = 26;

    public bool DockAutoHide { get; private set; } = true;

    private float _dockVisual = 0f;
    private float _dockTarget = 0f;
    private float _animStartValue = 0f;
    private float _animElapsedMs = 0f;
    private float _lastDtMs = 0f;
    private float _animDurationMs = 0f;
    private uint _lastHoverTick;
    private ulong _lastPerfCounter;
    private double _perfFreqMs;
    private readonly float[] _captionHoverAnim = new float[3];

    private uint _restoreUntil;
    private int _windowScale = Scale;
    private int _savedX, _savedY;
    private bool _isMaximized;
    private int _preMaxX, _preMaxY, _preMaxW, _preMaxH;

    private BitmapFont _font = null!;
    private const int TextScale = 2;
    private MenuBar _menu = null!;


    // DMG
    private const int ScreenWidth = 160;
    private const int ScreenHeight = 144;
    private const int Scale = 3;

    private string _romPath = "";
    private DMG? _dmg;
    private bool _quitRequested;

    public string? DroppedRom { get; private set; }

    private const int SlotCount = 10;

    private const int ResizeBorder = 5;
    private const int ButtonW = 36;
    private SDL.SDL_HitTest _hitTest = null!;
    private int _mouseX, _mouseY;

    public RendererDMG()
    {
        int winW = ScreenWidth * Scale + Border * 2;
        int winH = ScreenHeight * Scale + Border + (DockAutoHide ? Border : DockHeight);

        SDL.SDL_Init(SDL.SDL_INIT_VIDEO | SDL.SDL_INIT_GAMECONTROLLER);

        _window = SDL.SDL_CreateWindow("DMG Emulator",
            SDL.SDL_WINDOWPOS_CENTERED, SDL.SDL_WINDOWPOS_CENTERED, winW, winH,
            SDL.SDL_WindowFlags.SDL_WINDOW_SHOWN
            | SDL.SDL_WindowFlags.SDL_WINDOW_BORDERLESS
            | SDL.SDL_WindowFlags.SDL_WINDOW_RESIZABLE);
        SDL.SDL_SetWindowMinimumSize(_window,
            ScreenWidth + Border * 2,
            ScreenHeight + DockHeight + Border);
        _renderer = SDL.SDL_CreateRenderer(_window, -1, SDL.SDL_RendererFlags.SDL_RENDERER_ACCELERATED);
        SDL.SDL_SetRenderDrawBlendMode(_renderer, SDL.SDL_BlendMode.SDL_BLENDMODE_BLEND);
        _texture = SDL.SDL_CreateTexture(_renderer,
            SDL.SDL_PIXELFORMAT_RGB24, (int)SDL.SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, ScreenWidth, ScreenHeight);
        ResetDockAnimation(DockAutoHide ? 0f : 1f);
        _perfFreqMs = SDL.SDL_GetPerformanceFrequency() / 1000.0;
        _lastPerfCounter = SDL.SDL_GetPerformanceCounter();

        _hitTest = HitTest;
        SDL.SDL_SetWindowHitTest(_window, _hitTest, IntPtr.Zero);
        _font = new BitmapFont(_renderer,
            Path.Combine(AppContext.BaseDirectory, "Assets", "font.png"),
            charW: 4, charH: 6, cols: 16);
        _menu = new MenuBar(_font, TextScale);
        BuildMenu();
    }

    public void Render(byte[] framebuffer)
    {
        EnforceWindowSize();
        UpdateDock();

        unsafe
        {
            fixed (byte* ptr = framebuffer)
            {
                SDL.SDL_UpdateTexture(_texture, IntPtr.Zero, (IntPtr)ptr, ScreenWidth * 3);
            }
        }

        SDL.SDL_SetRenderDrawColor(_renderer, FrameR, FrameG, FrameB, 255);
        SDL.SDL_RenderClear(_renderer);

        SDL.SDL_Rect game = GetGameRect();
        SDL.SDL_RenderCopy(_renderer, _texture, IntPtr.Zero, ref game);

        DrawDock();
        SDL.SDL_RenderPresent(_renderer);
    }

    private SDL.SDL_Rect GetGameRect()
    {
        SDL.SDL_GetWindowSize(_window, out int w, out int h);

        if (IsFullscreen)
        {
            int topF = DockAutoHide ? 0 : DockHeight;
            int availWF = w;
            int availHF = h - topF;

            int gh = availHF;
            int gw = gh * ScreenWidth / ScreenHeight;
            if (gw > availWF)
            {
                gw = availWF;
                gh = gw * ScreenHeight / ScreenWidth;
            }

            return new SDL.SDL_Rect
            {
                x = (availWF - gw) / 2,
                y = topF + (availHF - gh) / 2,
                w = gw,
                h = gh
            };
        }

        int top = DockAutoHide ? Border : DockHeight;
        int availW = w - Border * 2;
        int availH = h - top - Border;

        int scale = Math.Max(1, Math.Min(availW / ScreenWidth, availH / ScreenHeight));
        int gwW = ScreenWidth * scale;
        int ghW = ScreenHeight * scale;

        return new SDL.SDL_Rect
        {
            x = Border + (availW - gwW) / 2,
            y = top + (availH - ghW) / 2,
            w = gwW,
            h = ghW
        };
    }

    private static float EaseOutQuad(float t) => 1f - (1f - t) * (1f - t);

    private static float EaseOutCubic(float t)
    {
        float inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    private static float EaseInOutCubic(float t)
    {
        if (t < 0.5f)
            return 4f * t * t * t;
        float f = -2f * t + 2f;
        return 1f - (f * f * f) * 0.5f;
    }

    private void ResetDockAnimation(float value)
    {
        _dockVisual = value;
        _dockTarget = value;
        _animStartValue = value;
        _animElapsedMs = 0f;
        _animDurationMs = 0f;
    }

    private int GetCurrentDockHeight()
    {
        if (!DockAutoHide)
            return DockHeight;
        int baseH = IsFullscreen ? 0 : Border;
        return (int)MathF.Round(baseH + (DockHeight - baseH) * _dockVisual);
    }

    private void UpdateDock()
    {
        ulong prefNow = SDL.SDL_GetPerformanceCounter();
        _lastDtMs = (float)Math.Min((prefNow - _lastPerfCounter) / _perfFreqMs, 50.0);
        _lastPerfCounter = prefNow;

        if (!DockAutoHide)
        {
            if (_dockVisual != 1f || _dockTarget != 1f)
                ResetDockAnimation(1f);
            SDL.SDL_GetGlobalMouseState(out int gmx, out int gmy);
            SDL.SDL_GetWindowPosition(_window, out int wpx, out int wpy);
            UpdateCaptionHoverAnim(gmx - wpx, gmy - wpy);
            return;
        }

        uint now = SDL.SDL_GetTicks();
        uint winFlags = SDL.SDL_GetWindowFlags(_window);
        bool minimized = (winFlags & (uint)SDL.SDL_WindowFlags.SDL_WINDOW_MINIMIZED) != 0;
        bool mouseFocus = (winFlags & (uint)SDL.SDL_WindowFlags.SDL_WINDOW_MOUSE_FOCUS) != 0;

        SDL.SDL_GetGlobalMouseState(out int gx, out int gy);
        SDL.SDL_GetWindowPosition(_window, out int wx, out int wy);
        SDL.SDL_GetWindowSize(_window, out int ww, out _);
        int mx = gx - wx;
        int my = gy - wy;

        if (!mouseFocus && !_menu.IsOpen)
            _menu.ClearHover();

        int zone = _dockVisual > 0.01f ? DockHeight : HoverZone;
        bool hover = !minimized && mx >= 0 && mx < ww && my >= 0 && my < zone;

        if (hover || _menu.IsOpen)
            _lastHoverTick = now;
        bool wantOpen = hover || (now - _lastHoverTick) < HideDelayMs || _menu.IsOpen;
        float desiredTarget = wantOpen ? 1f : 0f;
        if (desiredTarget != _dockTarget)
        {
            _dockTarget = desiredTarget;
            _animStartValue = _dockVisual;
            _animElapsedMs = 0f;
            float baseDuration = desiredTarget > _animStartValue
              ? ShowDurationMs : HideDurationMs;
            _animDurationMs = baseDuration * MathF.Abs(_dockTarget - _animStartValue);
        }

        if (_dockVisual != _dockTarget)
        {
            if (_animDurationMs <= 0.001f)
                _dockVisual = _dockTarget;
            else
            {
                _animElapsedMs = Math.Min(_animDurationMs, _animElapsedMs + _lastDtMs);
                float u = Math.Clamp(_animElapsedMs / _animDurationMs, 0f, 1f);
                float eased = _dockTarget > _animStartValue ? EaseOutCubic(u) : EaseInOutCubic(u);
                _dockVisual = _animStartValue + (_dockTarget - _animStartValue) * eased;
                if (u >= 1f)
                    _dockVisual = _dockTarget;
            }
        }

        UpdateCaptionHoverAnim(mx, my);
    }

    private void UpdateCaptionHoverAnim(int mx, int my)
    {
        if (_lastDtMs <= 0f) return;
        bool canHover = !IsFullscreen && _dockVisual >= DockInteractiveThreshold;
        float step = _lastDtMs / CaptionHoverFadeMs;
        for (int i = 0; i < 3; i++)
        {
            var r = ButtonRect(i);
            bool hover = canHover && mx >= r.x && mx < r.x + r.w && my >= r.y && my < r.y + r.h;
            _captionHoverAnim[i] = hover
                ? Math.Min(1f, _captionHoverAnim[i] + step)
                : Math.Max(0f, _captionHoverAnim[i] - step);
        }
    }

    private void DrawDock()
    {
        if (_dockVisual <= 0.001f) return;

        SDL.SDL_GetWindowSize(_window, out int w, out int h);
        int currentH = GetCurrentDockHeight();
        if (currentH <= 0) return;

        _menu.Update(0, DockHeight, w, h, _lastDtMs);

        SDL.SDL_Rect bar = new SDL.SDL_Rect { x = 0, y = 0, w = w, h = currentH };
        SDL.SDL_SetRenderDrawColor(_renderer, FrameR, FrameG, FrameB, 255);
        SDL.SDL_RenderFillRect(_renderer, ref bar);

        float contentT = DockAutoHide ? Math.Clamp((_dockVisual - 0.2f) / 0.8f, 0f, 1f) : 1f;
        byte contentAlpha = (byte)Math.Clamp((int)MathF.Round(255f * EaseOutQuad(contentT)), 0, 255);

        if (contentAlpha > 0)
        {
            SDL.SDL_RenderSetClipRect(_renderer, ref bar);
            _menu.DrawBar(_renderer, contentAlpha);
            if (!IsFullscreen)
                DrawCaptionButtons(contentAlpha);
            SDL.SDL_RenderSetClipRect(_renderer, IntPtr.Zero);
        }

        _menu.DrawDropDowns(_renderer);
    }

    private void SetDockAutoHide(bool autoHide)
    {
        if (DockAutoHide == autoHide) return;
        DockAutoHide = autoHide;

        if (!IsFullscreen && !IsMaximized)
            ApplyWindowSize();

        ResetDockAnimation(autoHide ? 0f : 1f);
    }

    public void BuildMenu()
    {
        _menu.Tops.Add(new MenuItem
        {
            Label = "FILE",
            Children = new()
        {
            new MenuItem { Label = "LOAD ROM...", Shortcut = "CTRL+O", OnClick = () => Console.WriteLine("Load Rom") },
            new MenuItem { Label = "RECENT FILES", Children = new()
            {
                new MenuItem { Label = "(EMPTY)", IsEnabled = () => false },
                MenuItem.Sep(),
                new MenuItem { Label = "CLEAR RECENT FILES", OnClick = () => Console.WriteLine("Clear Recent") },
            }},
            MenuItem.Sep(),
            new MenuItem { Label = "OPEN EMU FOLDER", OnClick = () => Console.WriteLine("Open Emu Folder")},
            MenuItem.Sep(),
            new MenuItem { Label = "EXIT", Shortcut = "CTRL+Q", OnClick = () => RequestExit() },
        }
        });

        _menu.Tops.Add(new MenuItem
        {
            Label = "EMULATION",
            Children = new()
        {
            new MenuItem { Label = "PAUSE", Shortcut = "F4", IsChecked = () => _dmg?.Paused ?? false, OnClick = () => _dmg?.TogglePause() },
            new MenuItem { Label = "STOP", Shortcut = "F5", OnClick = () => Console.WriteLine("Stop") },
            new MenuItem { Label = "RESTART", Shortcut = "F6", OnClick = () => RestartRom() },
            MenuItem.Sep(),
            new MenuItem { Label = "LOAD STATE", Children =
                Enumerable.Range(1, SlotCount).Select(i => StateItem(false, i)).ToList() },
            new MenuItem { Label = "SAVE STATE", Children =
                Enumerable.Range(1, SlotCount).Select(i => StateItem(true, i)).ToList() },
            MenuItem.Sep(),
            new MenuItem { Label = "CONFIGURE...", Shortcut = "CTRL+,", OnClick = () => Console.WriteLine("Configure") },
        }
        });

        _menu.Tops.Add(new MenuItem
        {
            Label = "VIEW",
            Children = new()
        {
            new MenuItem { Label = "FULLSCREEN", Shortcut = "F11", IsChecked = () => IsFullscreen, OnClick = () => ToggleFullscreen() },
            new MenuItem { Label = "WINDOW SIZE", Children = new()
            {
                ScaleItem(2),
                ScaleItem(3),
                ScaleItem(4)
            }},
            MenuItem.Sep(),
            new MenuItem { Label = "THEME", Children = new()
            {
                new MenuItem { Label = "THEME 1", OnClick = () => Console.WriteLine("THEME 1") },
                new MenuItem { Label = "THEME 2", OnClick = () => Console.WriteLine("THEME 2") },
                MenuItem.Sep(),
                new MenuItem { Label = "CONFIGURE...", OnClick = () => Console.WriteLine("Configure") },
            }},
            MenuItem.Sep(),
            new MenuItem { Label = "PIN DOCK", Shortcut = "F10",
                IsChecked = () => !DockAutoHide,
                OnClick = () => SetDockAutoHide(!DockAutoHide) },
        }
        });

        _menu.Tops.Add(new MenuItem
        {
            Label = "HELP",
            Children = new()
        {
            new MenuItem { Label = "GITHUB REPOSITORY", OnClick = () => Console.WriteLine("GitHub") },
            new MenuItem { Label = "ABOUT", Shortcut = "F1", OnClick = () => Console.WriteLine("About") },
        }
        });
    }

    public bool HandleEvents(Joypad joypad, string romPath, DMG dmg)
    {
        _romPath = romPath;
        _dmg = dmg;
        while (SDL.SDL_PollEvent(out SDL.SDL_Event e) != 0)
        {
            if (e.type == SDL.SDL_EventType.SDL_QUIT)
                return false;

            if (e.type == SDL.SDL_EventType.SDL_DROPFILE)
            {
                string? path = Marshal.PtrToStringUTF8(e.drop.file);

                if (path != null &&
                    (path.EndsWith(".gb", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".gbc", StringComparison.OrdinalIgnoreCase)))
                {
                    DroppedRom = path;
                    return false;
                }
            }

            if (e.type == SDL.SDL_EventType.SDL_KEYDOWN)
            {
                if (e.key.repeat == 0 && _menu.TryHotKey(e.key.keysym.sym, e.key.keysym.mod))
                    continue;
            }

            if (e.type == SDL.SDL_EventType.SDL_CONTROLLERDEVICEADDED)
            {
                if (_controller == IntPtr.Zero)
                    _controller = SDL.SDL_GameControllerOpen(e.cdevice.which);
            }
            else if (e.type == SDL.SDL_EventType.SDL_CONTROLLERDEVICEREMOVED)
            {
                if (_controller != IntPtr.Zero)
                {
                    SDL.SDL_GameControllerClose(_controller);
                    _controller = IntPtr.Zero;
                }
            }

            // Mouse events
            if (e.type == SDL.SDL_EventType.SDL_MOUSEMOTION)
            {
                _mouseX = e.motion.x;
                _mouseY = e.motion.y;
                _menu.OnMouseMove(e.motion.x, e.motion.y);
            }
            else if (e.type == SDL.SDL_EventType.SDL_MOUSEBUTTONDOWN)
            {
                if (e.button.button == SDL.SDL_BUTTON_LEFT && HandleCaptionButton(e.button.x, e.button.y))
                    continue;
                _menu.OnMouseDown(e.button.x, e.button.y, e.button.button);
            }
            if (e.type == SDL.SDL_EventType.SDL_WINDOWEVENT &&
                e.window.windowEvent == SDL.SDL_WindowEventID.SDL_WINDOWEVENT_SIZE_CHANGED)
            {
                OnWindowResized();
            }

            // Keyboard events
            if (e.type == SDL.SDL_EventType.SDL_KEYDOWN)
            {
                Key? key = MapKey(e.key.keysym.sym);
                if (key.HasValue) joypad?.KeyDown(key.Value);
                if (e.key.keysym.sym == SDL.SDL_Keycode.SDLK_ESCAPE) _menu.Close();
            }
            else if (e.type == SDL.SDL_EventType.SDL_KEYUP)
            {
                Key? key = MapKey(e.key.keysym.sym);
                if (key.HasValue) joypad?.KeyUp(key.Value);
            }

            // Controller events
            if (e.type == SDL.SDL_EventType.SDL_CONTROLLERBUTTONDOWN)
            {
                Key? key = MapController((SDL.SDL_GameControllerButton)e.cbutton.button);
                if (key.HasValue) joypad?.KeyDown(key.Value);
            }
            else if (e.type == SDL.SDL_EventType.SDL_CONTROLLERBUTTONUP)
            {
                Key? key = MapController((SDL.SDL_GameControllerButton)e.cbutton.button);
                if (key.HasValue) joypad?.KeyUp(key.Value);
            }
        }
        return !_quitRequested;
    }

    private Key? MapKey(SDL.SDL_Keycode keycode)
    {
        return keycode switch
        {
            SDL.SDL_Keycode.SDLK_RIGHT => Key.Right,
            SDL.SDL_Keycode.SDLK_LEFT => Key.Left,
            SDL.SDL_Keycode.SDLK_UP => Key.Up,
            SDL.SDL_Keycode.SDLK_DOWN => Key.Down,
            SDL.SDL_Keycode.SDLK_x => Key.A,
            SDL.SDL_Keycode.SDLK_z => Key.B,
            SDL.SDL_Keycode.SDLK_RETURN => Key.Start,
            SDL.SDL_Keycode.SDLK_BACKSPACE => Key.Select,
            _ => null
        };
    }

    private Key? MapController(SDL.SDL_GameControllerButton button)
    {
        return button switch
        {
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_RIGHT => Key.Right,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_LEFT => Key.Left,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_UP => Key.Up,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_DOWN => Key.Down,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_A => Key.A,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_B => Key.B,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_START => Key.Start,
            SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_BACK => Key.Select,
            _ => null
        };
    }

    public void Destroy()
    {
        SDL.SDL_DestroyTexture(_texture);
        _font.Dispose();
        SDL.SDL_DestroyRenderer(_renderer);
        SDL.SDL_DestroyWindow(_window);
        SDL.SDL_Quit();
    }

    private int WindowW() => ScreenWidth * _windowScale + Border * 2;
    private int WindowH() => ScreenHeight * _windowScale + (DockAutoHide ? Border : DockHeight) + Border;
    private bool IsFullscreen =>
        (SDL.SDL_GetWindowFlags(_window) & (uint)SDL.SDL_WindowFlags.SDL_WINDOW_FULLSCREEN_DESKTOP) != 0;
    private bool IsMaximized =>
        _isMaximized || (SDL.SDL_GetWindowFlags(_window) & (uint)SDL.SDL_WindowFlags.SDL_WINDOW_MAXIMIZED) != 0;

    private void ApplyWindowSize()
    {
        SDL.SDL_GetWindowSize(_window, out int w, out int h);
        if (w != WindowW() || h != WindowH())
            SDL.SDL_SetWindowSize(_window, WindowW(), WindowH());
    }

    private void ToggleFullscreen()
    {
        uint now = SDL.SDL_GetTicks();
        _isMaximized = false;

        if (!IsFullscreen)
        {
            SDL.SDL_SetWindowFullscreen(_window, (uint)SDL.SDL_WindowFlags.SDL_WINDOW_FULLSCREEN_DESKTOP);
        }
        else
        {
            SDL.SDL_SetWindowFullscreen(_window, 0);
            _restoreUntil = now + 500;
            ApplyWindowSize();
            SDL.SDL_SetWindowPosition(_window, _savedX, _savedY);
        }
    }

    private void ToggleMaximized()
    {
        if (IsFullscreen) return;

        if (!IsMaximized)
        {
            SDL.SDL_GetWindowPosition(_window, out _preMaxX, out _preMaxY);
            SDL.SDL_GetWindowSize(_window, out _preMaxW, out _preMaxH);

            int displayIndex = SDL.SDL_GetWindowDisplayIndex(_window);
            if (displayIndex < 0)
                displayIndex = 0;

            if (SDL.SDL_GetDisplayUsableBounds(displayIndex, out SDL.SDL_Rect bounds) == 0)
            {
                _isMaximized = true;
                SDL.SDL_SetWindowPosition(_window, bounds.x, bounds.y);
                SDL.SDL_SetWindowSize(_window, bounds.w, bounds.h);
            }
            else
                SDL.SDL_MaximizeWindow(_window);
        }
        else
        {
            _isMaximized = false;
            if ((SDL.SDL_GetWindowFlags(_window) & (uint)SDL.SDL_WindowFlags.SDL_WINDOW_MAXIMIZED) != 0)
                SDL.SDL_RestoreWindow(_window);

            int w = _preMaxW > 0 ? _preMaxW : WindowW();
            int h = _preMaxH > 0 ? _preMaxH : WindowH();
            SDL.SDL_SetWindowSize(_window, w, h);
            SDL.SDL_SetWindowPosition(_window, _preMaxX, _preMaxY);
        }
    }

    private void OnWindowResized()
    {
        if (IsFullscreen || IsMaximized || _restoreUntil != 0) return;

        SDL.SDL_GetWindowSize(_window, out int w, out int h);
        int top = DockAutoHide ? Border : DockHeight;
        int s = Math.Min((w - Border * 2) / ScreenWidth, (h - top - Border) / ScreenHeight);
        _windowScale = Math.Max(1, s);
    }

    private void EnforceWindowSize()
    {
        if (IsFullscreen || IsMaximized) return;

        if (_restoreUntil != 0)
        {
            if (SDL.SDL_GetTicks() > _restoreUntil)
                _restoreUntil = 0;
            else
            {
                ApplyWindowSize();
                SDL.SDL_GetWindowPosition(_window, out int x, out int y);
                if (x != _savedX || y != _savedY)
                    SDL.SDL_SetWindowPosition(_window, _savedX, _savedY);
                return;
            }
        }

        SDL.SDL_GetWindowPosition(_window, out _savedX, out _savedY);
    }

    private void SetWindowScale(int s)
    {
        if (IsFullscreen) return;
        if (IsMaximized)
        {
            _isMaximized = false;
            SDL.SDL_RestoreWindow(_window);
        }

        SDL.SDL_GetWindowPosition(_window, out int px, out int py);
        SDL.SDL_GetWindowSize(_window, out int ow, out int oh);

        _windowScale = s;
        int nw = WindowW(), nh = WindowH();

        int nx = px + (ow - nw) / 2;
        int ny = Math.Max(0, py + (oh - nh) / 2);

        SDL.SDL_SetWindowSize(_window, nw, nh);
        SDL.SDL_SetWindowPosition(_window, nx, ny);

        _savedX = nx;
        _savedY = ny;
    }

    private MenuItem ScaleItem(int s) => new MenuItem
    {
        Label = $"x{s}",
        Shortcut = $"CTRL+{s}",
        IsChecked = () => !IsFullscreen && _windowScale == s,
        OnClick = () => SetWindowScale(s)
    };

    private void RequestExit() => _quitRequested = true;

    private void RestartRom()
    {
        DroppedRom = _romPath;
        _quitRequested = true;
    }

    private string SlotLabel(int slot)
    {
        if (_romPath == "")
            return $"STATE {slot}";
        string path = StateManager.GetPath(_romPath, slot);
        if (!File.Exists(path))
            return $"STATE {slot} (EMPTY)";

        DateTime t = File.GetLastWriteTime(path);
        return $"STATE {slot} ({t:yy-MM-dd |HH:mm:ss})";
    }

    private static string? SlotShortcut(bool save, int slot)
    {
        string key = save ? "F2" : "F3";
        return slot switch
        {
            1 => key,
            2 => $"SHIFT+{key}",
            _ => null
        };
    }

    private MenuItem StateItem(bool save, int slot) => new MenuItem
    {
        Label = $"STATE {slot}",
        LabelFunc = () => SlotLabel(slot),
        Shortcut = SlotShortcut(save, slot),
        OnClick = () => { if (save) SaveSlot(slot); else LoadSlot(slot); }
    };

    private void SaveSlot(int slot) { if (_dmg != null) StateManager.SaveState(_romPath, _dmg, slot); }
    private void LoadSlot(int slot)
    {
        if (_dmg == null || _romPath == "") return;
        if (!File.Exists(StateManager.GetPath(_romPath, slot))) return;
        if (_dmg != null) StateManager.LoadState(_romPath, _dmg, slot);
    }

    private SDL.SDL_HitTestResult HitTest(IntPtr win, IntPtr area, IntPtr data)
    {
        if (IsFullscreen)
            return SDL.SDL_HitTestResult.SDL_HITTEST_NORMAL;

        var p = Marshal.PtrToStructure<SDL.SDL_Point>(area);
        SDL.SDL_GetWindowSize(_window, out int w, out int h);

        bool dockVisible = _dockVisual >= DockInteractiveThreshold;

        if (!IsMaximized)
        {
            bool l = p.x < ResizeBorder, r = p.x >= w - ResizeBorder;
            bool t = dockVisible && p.y < ResizeBorder;
            bool b = p.y >= h - ResizeBorder;
            if (t && l) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_TOPLEFT;
            if (t && r) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_TOPRIGHT;
            if (b && l) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_BOTTOMLEFT;
            if (b && r) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_BOTTOMRIGHT;
            if (t) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_TOP;
            if (b) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_BOTTOM;
            if (l) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_LEFT;
            if (r) return SDL.SDL_HitTestResult.SDL_HITTEST_RESIZE_RIGHT;
        }

        if (dockVisible && p.y < GetCurrentDockHeight())
        {
            bool onMenu = p.x < _menu.BarEndX;
            bool onButtons = p.x >= w - 3 * ButtonW;
            if (!onMenu && !onButtons)
                return SDL.SDL_HitTestResult.SDL_HITTEST_DRAGGABLE;
        }

        return SDL.SDL_HitTestResult.SDL_HITTEST_NORMAL;
    }

    private SDL.SDL_Rect ButtonRect(int i)
    {
        SDL.SDL_GetWindowSize(_window, out int w, out _);
        return new SDL.SDL_Rect { x = w - (3 - i) * ButtonW, y = 0, w = ButtonW, h = DockHeight };
    }

    private void DrawCaptionButtons(byte alpha)
    {
        for (int i = 0; i < 3; i++)
        {
            var r = ButtonRect(i);
            float hoverT = _captionHoverAnim[i];
            if (hoverT > 0.001f)
            {
                byte hiAlpha = (byte)Math.Clamp((int)MathF.Round(alpha * hoverT), 0, 255);
                SDL.SDL_SetRenderDrawColor(_renderer, 200, 40, 44, hiAlpha);
                SDL.SDL_RenderFillRect(_renderer, ref r);
            }

            SDL.SDL_SetRenderDrawColor(_renderer, 240, 200, 200, alpha);
            int cx = r.x + r.w / 2, cy = r.y + r.h / 2, s = 5;

            if (i == 0)
                SDL.SDL_RenderDrawLine(_renderer, cx - s, cy, cx + s, cy);
            else if (i == 1)
            {
                if (IsMaximized)
                {
                    var a = new SDL.SDL_Rect { x = cx - s, y = cy - s + 2, w = 2 * s - 2, h = 2 * s - 2 };
                    var b = new SDL.SDL_Rect { x = cx - s + 2, y = cy - s, w = 2 * s - 2, h = 2 * s - 2 };
                    SDL.SDL_RenderDrawRect(_renderer, ref a);
                    SDL.SDL_RenderDrawRect(_renderer, ref b);
                }
                else
                {
                    var sq = new SDL.SDL_Rect { x = cx - s, y = cy - s, w = 2 * s, h = 2 * s };
                    SDL.SDL_RenderDrawRect(_renderer, ref sq);
                }
            }
            else
            {
                SDL.SDL_RenderDrawLine(_renderer, cx - s, cy - s, cx + s, cy + s);
                SDL.SDL_RenderDrawLine(_renderer, cx - s, cy + s, cx + s, cy - s);
            }
        }
    }

    private bool HandleCaptionButton(int mx, int my)
    {
        if (IsFullscreen || _dockVisual < DockInteractiveThreshold)
            return false;
        for (int i = 0; i < 3; i++)
        {
            var r = ButtonRect(i);
            if (mx < r.x || mx >= r.x + r.w || my < r.y || my >= r.y + r.h) continue;

            _menu.Close();
            if (i == 0)
                SDL.SDL_MinimizeWindow(_window);
            else if (i == 1)
                ToggleMaximized();
            else
                RequestExit();
            return true;
        }
        return false;
    }
}
