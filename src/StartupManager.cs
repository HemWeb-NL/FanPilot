using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace FanPilot
{
    /// <summary>
    /// "Start with Windows" via a Task Scheduler logon task with highest privileges, so the
    /// elevated app starts without a UAC prompt. (A Run registry key cannot start elevated apps.)
    /// </summary>
    internal static class StartupManager
    {
        private const string TaskName = "FanPilot";

        public static bool IsEnabled()
        {
            int code;
            RunSchtasks("/Query /TN \"" + TaskName + "\"", out code);
            return code == 0;
        }

        public static bool Enable(string exePath)
        {
            // Runs at sign-in of ANY user (the tray icon needs a desktop session), elevated for administrators,
            // with no execution time limit (the default would kill the app after 72 h) and also on battery.
            // S-1-5-32-545 = BUILTIN\Users.
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Author>FanPilot</Author><Description>Starts FanPilot fan control when you sign in.</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><Delay>PT10S</Delay></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><GroupId>S-1-5-32-545</GroupId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>5</Priority>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exePath) + "</Command><Arguments>--tray</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";

            string tmp = Path.Combine(Path.GetTempPath(), "FanPilot-task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            try
            {
                int code;
                string output = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", out code);
                if (code != 0) Log.Write("schtasks create failed: " + output);
                return code == 0;
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        public static bool Disable()
        {
            int code;
            string output = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out code);
            if (code != 0) Log.Write("schtasks delete failed: " + output);
            return code == 0;
        }

        private static string RunSchtasks(string args, out int exitCode)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            try
            {
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                    exitCode = p.ExitCode;
                    return output;
                }
            }
            catch (Exception ex)
            {
                exitCode = -1;
                return ex.Message;
            }
        }
    }
}
