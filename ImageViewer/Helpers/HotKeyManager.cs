using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ImageViewer.Helpers
{
    public class HotKeyManager : IDisposable
    {

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;

        private const int WM_HOTKEY = 0x0312;

        private readonly Window _window;
        private IntPtr _windowHandle;
        private HwndSource _source;
        private readonly Dictionary<int, Action> _hotKeyActions = new Dictionary<int, Action>();
        private int _currentId = 1000;

        public HotKeyManager(Window window)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));

            if (_window.IsLoaded)
            {
                InitializeHwndSource();
            }
            else
            {
                _window.Loaded += (s, e) => InitializeHwndSource();
            }
        }

        private void InitializeHwndSource()
        {
            try
            {
                var helper = new WindowInteropHelper(_window);
                _windowHandle = helper.Handle;

                if (_windowHandle != IntPtr.Zero)
                {
                    _source = HwndSource.FromHwnd(_windowHandle);
                    _source?.AddHook(HwndHook);
                    System.Diagnostics.Debug.WriteLine("HotKeyManager: 視窗控制代碼初始化成功");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("HotKeyManager: 獲取視窗控制代碼失敗");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"HotKeyManager: 初始化錯誤 - {ex.Message}");
            }
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (_hotKeyActions.TryGetValue(id, out var action))
                {
                    _window.Dispatcher.BeginInvoke(action);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        public int RegisterHotKey(ModifierKeys modifiers, Key key, Action action, bool noRepeat = true)
        {
            try
            {
                if (key == Key.None)
                {
                    System.Diagnostics.Debug.WriteLine("HotKeyManager: 跳過註冊 - 熱鍵為 None");
                    return -1;
                }

                if (_windowHandle == IntPtr.Zero)
                {
                    System.Diagnostics.Debug.WriteLine("HotKeyManager: 視窗控制代碼不可用");
                    return -1;
                }

                uint mod = 0;
                if (modifiers.HasFlag(ModifierKeys.Alt)) mod |= MOD_ALT;
                if (modifiers.HasFlag(ModifierKeys.Control)) mod |= MOD_CONTROL;
                if (modifiers.HasFlag(ModifierKeys.Shift)) mod |= MOD_SHIFT;
                if (modifiers.HasFlag(ModifierKeys.Windows)) mod |= MOD_WIN;
                if (noRepeat) mod |= MOD_NOREPEAT;

                var vk = KeyInterop.VirtualKeyFromKey(key);

                int id = _currentId++;

                if (RegisterHotKey(_windowHandle, id, mod, (uint)vk))
                {
                    _hotKeyActions[id] = action;

                    string keyString = GetKeyString(modifiers, key);
                    System.Diagnostics.Debug.WriteLine($"HotKeyManager: 註冊成功 - ID: {id}, Key: {keyString}");

                    return id;
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    System.Diagnostics.Debug.WriteLine($"HotKeyManager: 註冊失敗 - 錯誤碼: {error}");
                    return -1;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"HotKeyManager: 註冊異常 - {ex.Message}");
                return -1;
            }
        }

        public void UnregisterHotKey(int id)
        {
            try
            {
                if (id < 0) return;

                if (_windowHandle != IntPtr.Zero && _hotKeyActions.ContainsKey(id))
                {
                    UnregisterHotKey(_windowHandle, id);
                    _hotKeyActions.Remove(id);
                    System.Diagnostics.Debug.WriteLine($"HotKeyManager: 登出快捷鍵 - ID: {id}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"HotKeyManager: 登出失敗 - {ex.Message}");
            }
        }

        public void UnregisterAll()
        {
            try
            {
                if (_windowHandle != IntPtr.Zero)
                {
                    var ids = new List<int>(_hotKeyActions.Keys);
                    foreach (var id in ids)
                    {
                        UnregisterHotKey(_windowHandle, id);
                    }
                    _hotKeyActions.Clear();
                    System.Diagnostics.Debug.WriteLine("HotKeyManager: 已登出所有快捷鍵");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"HotKeyManager: 登出所有快捷鍵失敗 - {ex.Message}");
            }
        }

        private string GetKeyString(ModifierKeys modifiers, Key key)
        {
            var parts = new List<string>();

            if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

            parts.Add(key.ToString());

            return string.Join("+", parts);
        }

        public void Dispose()
        {
            UnregisterAll();

            if (_source != null)
            {
                _source.RemoveHook(HwndHook);
                _source = null;
            }
        }
    }
}
