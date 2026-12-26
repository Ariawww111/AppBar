using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AppBar.Core.Services
{
    public interface IStartupTaskStore
    {
        bool IsCurrent(string executablePath);
        void SetCurrent(string executablePath);
        void Remove();
    }

    public class StartupScheduledTaskStore : IStartupTaskStore
    {
        private const string DefaultTaskName = "AppBar";
        private const int TaskTriggerEvent = 0;
        private const int TaskTriggerLogon = 9;
        private const int TaskTriggerSessionStateChange = 11;
        private const int TaskSessionUnlock = 8;
        private const int TaskActionExec = 0;
        private const int TaskCreateOrUpdate = 6;
        private const int TaskLogonInteractiveToken = 3;
        private const int TaskInstancesParallel = 0;
        private const string PowerResumeEventQuery =
            "<QueryList><Query Id=\"0\" Path=\"System\">"
            + "<Select Path=\"System\">*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] "
            + "and (EventID=107 or EventID=507)]]</Select>"
            + "</Query></QueryList>";

        private readonly string _taskName;

        public StartupScheduledTaskStore()
            : this(DefaultTaskName)
        {
        }

        public StartupScheduledTaskStore(string taskName)
        {
            if (string.IsNullOrWhiteSpace(taskName))
            {
                throw new ArgumentException("Task name is required.", "taskName");
            }

            _taskName = taskName;
        }

        public string TaskName
        {
            get { return _taskName; }
        }

        public bool IsCurrent(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return false;
            }

            object service = null;
            object folder = null;
            object task = null;
            object definition = null;
            object settings = null;
            object triggers = null;
            object actions = null;
            object firstAction = null;
            try
            {
                service = ConnectService();
                folder = GetRootFolder(service);
                task = TryGetTask(folder, _taskName);
                if (task == null)
                {
                    return false;
                }

                if (!Convert.ToBoolean(GetProperty(task, "Enabled")))
                {
                    return false;
                }

                definition = GetProperty(task, "Definition");
                settings = GetProperty(definition, "Settings");
                if (!Convert.ToBoolean(GetProperty(settings, "Enabled")))
                {
                    return false;
                }

                triggers = GetProperty(definition, "Triggers");
                int triggerCount = Convert.ToInt32(GetProperty(triggers, "Count"));
                if (triggerCount < 2)
                {
                    return false;
                }

                actions = GetProperty(definition, "Actions");
                int actionCount = Convert.ToInt32(GetProperty(actions, "Count"));
                if (actionCount < 1)
                {
                    return false;
                }

                firstAction = GetIndexedProperty(actions, "Item", 1);
                string actionPath = Convert.ToString(GetProperty(firstAction, "Path"));
                if (string.IsNullOrWhiteSpace(actionPath))
                {
                    return false;
                }

                string normalizedAction = Path.GetFullPath(
                    Environment.ExpandEnvironmentVariables(actionPath.Trim('"')));
                string normalizedExpected = Path.GetFullPath(executablePath);
                return string.Equals(
                    normalizedAction,
                    normalizedExpected,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                ReleaseComObject(firstAction);
                ReleaseComObject(actions);
                ReleaseComObject(triggers);
                ReleaseComObject(settings);
                ReleaseComObject(definition);
                ReleaseComObject(task);
                ReleaseComObject(folder);
                ReleaseComObject(service);
            }
        }

        public void SetCurrent(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            {
                throw new FileNotFoundException("应用栏程序不存在。", executablePath);
            }

            string fullPath = Path.GetFullPath(executablePath);
            string workingDirectory = Path.GetDirectoryName(fullPath);
            string userId = GetCurrentUserId();

            try
            {
                RegisterTask(fullPath, workingDirectory, userId, true);
            }
            catch (UnauthorizedAccessException)
            {
                RegisterTask(fullPath, workingDirectory, userId, false);
            }
            catch (COMException)
            {
                RegisterTask(fullPath, workingDirectory, userId, false);
            }
        }

        public void Remove()
        {
            object service = null;
            object folder = null;
            try
            {
                service = ConnectService();
                folder = GetRootFolder(service);
                try
                {
                    InvokeMethod(folder, "DeleteTask", new object[] { _taskName, 0 });
                }
                catch (TargetInvocationException ex)
                {
                    if (!IsFileNotFound(ex.InnerException))
                    {
                        throw;
                    }
                }
                catch (FileNotFoundException)
                {
                }
                catch (COMException ex)
                {
                    if (!IsFileNotFound(ex))
                    {
                        throw;
                    }
                }
            }
            finally
            {
                ReleaseComObject(folder);
                ReleaseComObject(service);
            }
        }

        private void RegisterTask(
            string executablePath,
            string workingDirectory,
            string userId,
            bool includePowerResumeEvent)
        {
            object service = null;
            object folder = null;
            object definition = null;
            object registrationInfo = null;
            object settings = null;
            object triggers = null;
            object logonTrigger = null;
            object unlockTrigger = null;
            object eventTrigger = null;
            object actions = null;
            object execAction = null;
            object registered = null;

            try
            {
                service = ConnectService();
                folder = GetRootFolder(service);
                definition = InvokeMethod(service, "NewTask", new object[] { 0 });

                registrationInfo = GetProperty(definition, "RegistrationInfo");
                SetProperty(registrationInfo, "Description", "应用栏自动启动与唤醒恢复");

                settings = GetProperty(definition, "Settings");
                SetProperty(settings, "Enabled", true);
                SetProperty(settings, "DisallowStartIfOnBatteries", false);
                SetProperty(settings, "StopIfGoingOnBatteries", false);
                SetProperty(settings, "AllowHardTerminate", false);
                SetProperty(settings, "StartWhenAvailable", false);
                SetProperty(settings, "ExecutionTimeLimit", "PT0S");
                SetProperty(settings, "MultipleInstances", TaskInstancesParallel);

                triggers = GetProperty(definition, "Triggers");

                logonTrigger = InvokeMethod(triggers, "Create", new object[] { TaskTriggerLogon });
                SetProperty(logonTrigger, "Enabled", true);
                if (!string.IsNullOrWhiteSpace(userId))
                {
                    SetProperty(logonTrigger, "UserId", userId);
                }

                unlockTrigger = InvokeMethod(
                    triggers,
                    "Create",
                    new object[] { TaskTriggerSessionStateChange });
                SetProperty(unlockTrigger, "Enabled", true);
                SetProperty(unlockTrigger, "StateChange", TaskSessionUnlock);
                if (!string.IsNullOrWhiteSpace(userId))
                {
                    SetProperty(unlockTrigger, "UserId", userId);
                }

                if (includePowerResumeEvent)
                {
                    eventTrigger = InvokeMethod(
                        triggers,
                        "Create",
                        new object[] { TaskTriggerEvent });
                    SetProperty(eventTrigger, "Enabled", true);
                    SetProperty(eventTrigger, "Subscription", PowerResumeEventQuery);
                }

                actions = GetProperty(definition, "Actions");
                execAction = InvokeMethod(actions, "Create", new object[] { TaskActionExec });
                SetProperty(execAction, "Path", executablePath);
                if (!string.IsNullOrWhiteSpace(workingDirectory))
                {
                    SetProperty(execAction, "WorkingDirectory", workingDirectory);
                }

                registered = InvokeMethod(
                    folder,
                    "RegisterTaskDefinition",
                    new object[]
                    {
                        _taskName,
                        definition,
                        TaskCreateOrUpdate,
                        null,
                        null,
                        TaskLogonInteractiveToken,
                        null
                    });
            }
            catch (TargetInvocationException ex)
            {
                if (ex.InnerException != null)
                {
                    throw ex.InnerException;
                }

                throw;
            }
            finally
            {
                ReleaseComObject(registered);
                ReleaseComObject(execAction);
                ReleaseComObject(actions);
                ReleaseComObject(eventTrigger);
                ReleaseComObject(unlockTrigger);
                ReleaseComObject(logonTrigger);
                ReleaseComObject(triggers);
                ReleaseComObject(settings);
                ReleaseComObject(registrationInfo);
                ReleaseComObject(definition);
                ReleaseComObject(folder);
                ReleaseComObject(service);
            }
        }

        private static object ConnectService()
        {
            Type serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType == null)
            {
                throw new InvalidOperationException("系统任务计划服务不可用。");
            }

            object service = Activator.CreateInstance(serviceType);
            InvokeMethod(service, "Connect", new object[0]);
            return service;
        }

        private static object GetRootFolder(object service)
        {
            return InvokeMethod(service, "GetFolder", new object[] { "\\" });
        }

        private static object TryGetTask(object folder, string taskName)
        {
            try
            {
                return InvokeMethod(folder, "GetTask", new object[] { taskName });
            }
            catch (TargetInvocationException ex)
            {
                if (IsFileNotFound(ex.InnerException))
                {
                    return null;
                }

                throw;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (COMException ex)
            {
                if (IsFileNotFound(ex))
                {
                    return null;
                }

                throw;
            }
        }

        private static string GetCurrentUserId()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (identity != null && !string.IsNullOrWhiteSpace(identity.Name))
                    {
                        return identity.Name;
                    }
                }
            }
            catch (Exception)
            {
            }

            if (!string.IsNullOrWhiteSpace(Environment.UserDomainName) &&
                !string.IsNullOrWhiteSpace(Environment.UserName))
            {
                return Environment.UserDomainName + "\\" + Environment.UserName;
            }

            return Environment.UserName;
        }

        private static bool IsFileNotFound(Exception ex)
        {
            if (ex is FileNotFoundException)
            {
                return true;
            }

            COMException comEx = ex as COMException;
            return comEx != null && comEx.ErrorCode == unchecked((int)0x80070002);
        }

        private static object GetProperty(object target, string propertyName)
        {
            return target.GetType().InvokeMember(
                propertyName,
                BindingFlags.GetProperty,
                null,
                target,
                null);
        }

        private static object GetIndexedProperty(object target, string propertyName, object index)
        {
            return target.GetType().InvokeMember(
                propertyName,
                BindingFlags.GetProperty,
                null,
                target,
                new[] { index });
        }

        private static void SetProperty(object target, string propertyName, object value)
        {
            target.GetType().InvokeMember(
                propertyName,
                BindingFlags.SetProperty,
                null,
                target,
                new[] { value });
        }

        private static object InvokeMethod(object target, string methodName, object[] args)
        {
            return target.GetType().InvokeMember(
                methodName,
                BindingFlags.InvokeMethod,
                null,
                target,
                args);
        }

        private static void ReleaseComObject(object value)
        {
            if (value != null && Marshal.IsComObject(value))
            {
                Marshal.FinalReleaseComObject(value);
            }
        }
    }
}
