using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using AppBar.Services;

namespace AppBar
{
    public partial class App : Application
    {
        private const string WatchdogArgument = "--watchdog";
        private const string WatchdogMutexName = @"Local\AppBar.Watchdog.8D52094B";
        private const string EnsureVisibleEventName = @"Local\AppBar.EnsureVisible.8D52094B";
        private Mutex _singleInstanceMutex;
        private bool _ownsMutex;
        private EventWaitHandle _ensureVisibleEvent;
        private RegisteredWaitHandle _ensureVisibleWaitHandle;
        private Mutex _watchdogMutex;
        private bool _ownsWatchdogMutex;
        private AppWatchdog _watchdog;
        private AppController _controller;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (IsWatchdogLaunch(e.Args))
            {
                StartWatchdog(e.Args);
                return;
            }

            bool createdNew;
            _singleInstanceMutex = new Mutex(true, @"Local\AppBar.SingleInstance.8D52094B", out createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                SignalExistingInstance();
                Shutdown(0);
                return;
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;

            try
            {
                _controller = new AppController(this);
                _controller.Start();
                StartEnsureVisibleListener();
                StartWatchdogProcess();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "应用栏启动失败：\n" + ex.Message,
                    "应用栏",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_ensureVisibleWaitHandle != null)
            {
                _ensureVisibleWaitHandle.Unregister(null);
                _ensureVisibleWaitHandle = null;
            }

            if (_ensureVisibleEvent != null)
            {
                _ensureVisibleEvent.Dispose();
                _ensureVisibleEvent = null;
            }

            if (_watchdog != null)
            {
                _watchdog.Dispose();
            }

            if (_controller != null)
            {
                _controller.Dispose();
            }

            if (_ownsMutex && _singleInstanceMutex != null)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
            }

            if (_singleInstanceMutex != null)
            {
                _singleInstanceMutex.Dispose();
            }

            if (_ownsWatchdogMutex && _watchdogMutex != null)
            {
                try
                {
                    _watchdogMutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
            }

            if (_watchdogMutex != null)
            {
                _watchdogMutex.Dispose();
            }

            base.OnExit(e);
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            if (_watchdog != null)
            {
                _watchdog.Dispose();
            }

            base.OnSessionEnding(e);
        }

        private static bool IsWatchdogLaunch(string[] args)
        {
            return args != null &&
                args.Length > 0 &&
                string.Equals(args[0], WatchdogArgument, StringComparison.Ordinal);
        }

        private void StartWatchdog(string[] args)
        {
            int processId;
            if (args.Length < 2 || !int.TryParse(args[1], out processId))
            {
                Shutdown(2);
                return;
            }

            bool createdNew;
            _watchdogMutex = new Mutex(
                true,
                WatchdogMutexName,
                out createdNew);
            _ownsWatchdogMutex = createdNew;
            if (!createdNew)
            {
                Shutdown(0);
                return;
            }

            _watchdog = new AppWatchdog(Assembly.GetExecutingAssembly().Location);
            _watchdog.Start(processId);
        }

        private void StartWatchdogProcess()
        {
            if (WatchdogIsRunning())
            {
                return;
            }

            try
            {
                string executable = Assembly.GetEntryAssembly().Location;
                using (Process current = Process.GetCurrentProcess())
                {
                    ProcessStartInfo startInfo = new ProcessStartInfo
                    {
                        FileName = executable,
                        Arguments = WatchdogArgument + " " + current.Id.ToString(),
                        WorkingDirectory = Path.GetDirectoryName(executable),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process watchdog = Process.Start(startInfo))
                    {
                        if (watchdog != null && _controller != null)
                        {
                            _controller.RecordWatchdogProcessLaunched(watchdog.Id);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (_controller != null)
                {
                    _controller.RecordWatchdogStartFailed(ex.Message);
                }
            }
        }

        private static bool WatchdogIsRunning()
        {
            try
            {
                using (Mutex existing = Mutex.OpenExisting(WatchdogMutexName))
                {
                    return true;
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        private void StartEnsureVisibleListener()
        {
            try
            {
                _ensureVisibleEvent = new EventWaitHandle(
                    false,
                    EventResetMode.AutoReset,
                    EnsureVisibleEventName);
                _ensureVisibleWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                    _ensureVisibleEvent,
                    OnEnsureVisibleSignaled,
                    null,
                    -1,
                    false);
            }
            catch (Exception)
            {
            }
        }

        private void OnEnsureVisibleSignaled(object state, bool timedOut)
        {
            if (timedOut || _controller == null)
            {
                return;
            }

            _controller.HandleExternalWakeSignal();
        }

        private static void SignalExistingInstance()
        {
            try
            {
                using (EventWaitHandle existing = EventWaitHandle.OpenExisting(EnsureVisibleEventName))
                {
                    existing.Set();
                }
            }
            catch (Exception)
            {
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show(
                "应用栏遇到未处理错误：\n" + e.Exception.Message,
                "应用栏",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}

