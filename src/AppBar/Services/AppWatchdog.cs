using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace AppBar.Services
{
    public class AppWatchdog : IDisposable
    {
        private readonly string _executablePath;
        private readonly DispatcherTimer _timer;
        private Process _watchedProcess;
        private bool _restarting;
        private bool _disposed;

        public AppWatchdog(string executablePath)
        {
            _executablePath = Path.GetFullPath(executablePath);
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _timer.Tick += Timer_Tick;
        }

        public void Start(int processId)
        {
            AttachProcess(processId);
            _timer.Start();
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Stop();
            _timer.Tick -= Timer_Tick;
            if (_watchedProcess != null)
            {
                _watchedProcess.Dispose();
                _watchedProcess = null;
            }
        }

        private void AttachProcess(int processId)
        {
            try
            {
                _watchedProcess = Process.GetProcessById(processId);
            }
            catch (Exception)
            {
                RestartMainProcess();
            }
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (_disposed || _restarting)
            {
                return;
            }

            if (_watchedProcess == null)
            {
                RestartMainProcess();
                return;
            }

            bool hasExited;
            try
            {
                hasExited = _watchedProcess.HasExited;
            }
            catch (Exception)
            {
                hasExited = true;
            }

            if (!hasExited)
            {
                return;
            }

            int exitCode = 1;
            try
            {
                exitCode = _watchedProcess.ExitCode;
            }
            catch (Exception)
            {
            }

            _watchedProcess.Dispose();
            _watchedProcess = null;

            if (exitCode == 0)
            {
                _disposed = true;
                _timer.Stop();
                Application.Current.Shutdown(0);
                return;
            }

            RestartMainProcess();
        }

        private void RestartMainProcess()
        {
            if (_disposed || _restarting)
            {
                return;
            }

            _restarting = true;
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = _executablePath,
                    WorkingDirectory = Path.GetDirectoryName(_executablePath),
                    UseShellExecute = true
                };
                Process process = Process.Start(startInfo);
                if (process != null)
                {
                    _watchedProcess = process;
                }
            }
            catch (Exception)
            {
                _watchedProcess = null;
            }
            finally
            {
                _restarting = false;
            }
        }
    }
}
