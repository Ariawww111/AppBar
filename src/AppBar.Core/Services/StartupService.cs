using System;

namespace AppBar.Core.Services
{
    public class StartupService
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AppBar";
        private readonly string _executablePath;
        private readonly IRegistryValueStore _registry;
        private readonly IStartupShortcutStore _shortcut;
        private readonly IStartupTaskStore _taskStore;

        public StartupService(string executablePath)
            : this(
                executablePath,
                new CurrentUserRegistryValueStore(),
                new StartupFolderShortcutStore(),
                new StartupScheduledTaskStore())
        {
        }

        public StartupService(
            string executablePath,
            IRegistryValueStore registry,
            IStartupShortcutStore shortcut)
            : this(executablePath, registry, shortcut, null)
        {
        }

        public StartupService(
            string executablePath,
            IRegistryValueStore registry,
            IStartupShortcutStore shortcut,
            IStartupTaskStore taskStore)
        {
            _executablePath = executablePath;
            if (registry == null)
            {
                throw new ArgumentNullException("registry");
            }

            if (shortcut == null)
            {
                throw new ArgumentNullException("shortcut");
            }

            _registry = registry;
            _shortcut = shortcut;
            _taskStore = taskStore;
        }

        public bool IsEnabled()
        {
            string value = _registry.GetValue(RunKeyPath, ValueName);
            bool registryEnabled =
                string.Equals(value, BuildCommand(), StringComparison.OrdinalIgnoreCase);
            bool taskEnabled = _taskStore != null && _taskStore.IsCurrent(_executablePath);
            return registryEnabled || _shortcut.IsCurrent(_executablePath) || taskEnabled;
        }

        public void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                string expectedCommand = BuildCommand();
                string currentCommand = _registry.GetValue(RunKeyPath, ValueName);
                if (!string.Equals(currentCommand, expectedCommand, StringComparison.OrdinalIgnoreCase))
                {
                    _registry.SetValue(RunKeyPath, ValueName, expectedCommand);
                }

                if (!_shortcut.IsCurrent(_executablePath))
                {
                    _shortcut.SetCurrent(_executablePath);
                }

                if (_taskStore != null && !_taskStore.IsCurrent(_executablePath))
                {
                    _taskStore.SetCurrent(_executablePath);
                }
            }
            else
            {
                _registry.DeleteValue(RunKeyPath, ValueName);
                _shortcut.Remove();
                if (_taskStore != null)
                {
                    _taskStore.Remove();
                }
            }
        }

        private string BuildCommand()
        {
            return "\"" + _executablePath + "\"";
        }
    }
}

