using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

internal sealed class SyncDashboard
{
    private enum TaskState { Unknown, Disabled, Queued, Ready, Running }

    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    private static readonly Regex ExportLine = new Regex(
        @"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}),\d+ INFO Google Docs 추가: (?<count>\d+)건$");
    private static readonly Regex GoogleWarning = new Regex(@" WARNING Google 연동 재시도 대기: (?<reason>인증|\d+)$");
    private static readonly Regex DocumentId = new Regex(@"\A[A-Za-z0-9_-]+\z");

    private readonly Window window;
    private readonly string taskName;
    private readonly string logPath;
    private readonly string destinationPath;
    private readonly string summaryPath;
    private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private dynamic taskFolder;
    private string actionError;
    private TaskState? pendingTarget;
    private DateTime pendingDeadline;
    private string logStamp;
    private Activity activity = new Activity();

    private sealed class Activity
    {
        public DateTime? LastSuccess;
        public int Count;
        public string Warning;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // An isolated task and data folder can be supplied for local verification.
        string taskName = args.Length > 0 ? args[0] : "KLEFDocsSync";
        string dataDirectory = args.Length > 1 ? args[1] : System.IO.Path.Combine(local, "KLEF-Docs-Sync");
        string summaryPath = args.Length > 2 ? args[2] : System.IO.Path.Combine(local, "KLEF-Helper", "summaries.json");
        try
        {
            var dashboard = new SyncDashboard(taskName, dataDirectory, summaryPath);
            return new Application().Run(dashboard.window);
        }
        catch (Exception error)
        {
            MessageBox.Show("동기화 화면을 열지 못했습니다.\n" + error.Message, "KLEF Docs Sync",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private SyncDashboard(string taskName, string dataDirectory, string summaryPath)
    {
        this.taskName = taskName;
        this.summaryPath = summaryPath;
        logPath = System.IO.Path.Combine(dataDirectory, "sync.log");
        destinationPath = System.IO.Path.Combine(dataDirectory, "destination.json");

        using (Stream layout = typeof(SyncDashboard).Assembly.GetManifestResourceStream("SyncDashboard.xaml"))
        {
            window = (Window)XamlReader.Load(layout);
        }

        Find<Button>("ToggleButton").Click += delegate { ToggleTask(); };
        Find<Button>("OpenDocs").Click += delegate { OpenDocument(); };
        Find<Button>("OpenLog").Click += delegate { OpenLog(); };
        timer.Tick += delegate { Update(); };
        window.Closed += delegate { timer.Stop(); };
        Update();
        timer.Start();
    }

    private T Find<T>(string name) where T : class
    {
        return (T)window.FindName(name);
    }

    private dynamic GetTask()
    {
        if (taskFolder == null)
        {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            scheduler.Connect();
            taskFolder = scheduler.GetFolder(@"\");
        }
        return taskFolder.GetTask(taskName);
    }

    private void RefreshActivity()
    {
        var backup = new FileInfo(logPath + ".1");
        var current = new FileInfo(logPath);
        string stamp = LogStamp(backup) + "|" + LogStamp(current);
        if (stamp == logStamp)
            return;

        var next = new Activity();
        try
        {
            foreach (FileInfo file in new[] { backup, current })
            {
                if (!file.Exists)
                    continue;
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                        ReadEvent(next, line);
                }
            }
            activity = next;
            logStamp = stamp;
        }
        catch (IOException) { } // A rotated log will be read on the next refresh.
        catch (UnauthorizedAccessException) { }
    }

    private static string LogStamp(FileInfo file)
    {
        return file.Exists ? file.Length + ":" + file.LastWriteTimeUtc.Ticks : "";
    }

    private static void ReadEvent(Activity result, string line)
    {
        Match success = ExportLine.Match(line);
        DateTime time;
        int count;
        if (success.Success && DateTime.TryParseExact(success.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out time) && int.TryParse(success.Groups["count"].Value, out count))
        {
            result.LastSuccess = time;
            result.Count = count;
            result.Warning = null;
        }
        else if (line.EndsWith(" INFO 공람 요약 동기화 시작", StringComparison.Ordinal))
        {
            result.Warning = null;
        }
        else
        {
            Match warning = GoogleWarning.Match(line);
            if (warning.Success)
            {
                string reason = warning.Groups["reason"].Value;
                result.Warning = reason == "인증" ? "Google 인증 오류로 재시도 중입니다."
                    : "Google 연결 오류(HTTP " + reason + ")로 재시도 중입니다.";
            }
            else if (line.Contains(" WARNING 다음 시도까지 대기: "))
            {
                result.Warning = "요약 읽기 또는 전송 중 오류가 발생해 재시도 중입니다.";
            }
        }
    }

    private string GetDocumentId()
    {
        try
        {
            var settings = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(destinationPath, Encoding.UTF8));
            object value;
            string id = settings != null && settings.TryGetValue("document_id", out value) ? value as string : null;
            return id != null && DocumentId.IsMatch(id) ? id : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string FormatLocalTime(DateTime time)
    {
        string format = time.Year == DateTime.Today.Year ? "M월 d일 tt h:mm" : "yyyy년 M월 d일 tt h:mm";
        return time.ToString(format, Korean);
    }

    private void Update()
    {
        TaskState state = TaskState.Unknown;
        string notice = actionError;
        try
        {
            dynamic task = GetTask();
            state = (TaskState)(int)task.State;
            if (state == TaskState.Ready && notice == null)
            {
                int result = task.LastTaskResult;
                // These are informational scheduler statuses for running, not yet run, and stopped.
                if (result != 0 && result != 0x41301 && result != 0x41303 && result != 0x41306)
                    notice = "이전 실행이 오류로 끝났습니다. 로그를 확인한 뒤 다시 시작할 수 있습니다.";
            }
        }
        catch (COMException) { taskFolder = null; }

        RefreshActivity();
        bool canToggle = false;
        string label;
        string hint;
        string buttonLabel = "동기화 시작";
        switch (state)
        {
            case TaskState.Running:
                label = "실행 중";
                hint = "이 창을 닫아도 백그라운드에서 계속 동작합니다.";
                buttonLabel = "동기화 중지";
                canToggle = true;
                notice = notice ?? activity.Warning;
                break;
            case TaskState.Ready:
                label = "중지됨";
                hint = "여기서 시작하거나 다음 Windows 로그인 때 자동으로 시작합니다.";
                canToggle = true;
                break;
            case TaskState.Queued:
                label = "시작 대기 중";
                hint = "Windows가 작업을 시작하기를 기다리고 있습니다.";
                break;
            case TaskState.Disabled:
                label = "사용 안 함";
                hint = "Windows 작업 스케줄러에서 작업을 사용하도록 설정하세요.";
                break;
            default:
                label = "상태 확인 불가";
                hint = "Windows의 KLEF Docs Sync 예약 작업에 연결하지 못했습니다.";
                break;
        }

        if (pendingTarget.HasValue)
        {
            if (pendingTarget == state || DateTime.UtcNow >= pendingDeadline)
                pendingTarget = null;
            else
            {
                buttonLabel = pendingTarget == TaskState.Running ? "시작하는 중" : "중지하는 중";
                canToggle = false;
            }
        }

        Find<Ellipse>("StatusDot").Fill = state == TaskState.Running ? Brushes.SeaGreen : Brushes.SlateGray;
        Find<TextBlock>("StatusText").Text = label;
        Find<TextBlock>("StatusHint").Text = hint;
        Button toggle = Find<Button>("ToggleButton");
        toggle.Content = buttonLabel;
        toggle.Style = (Style)window.FindResource(state == TaskState.Ready ? "PrimaryButton" : "QuietButton");
        toggle.IsEnabled = canToggle;
        Find<TextBlock>("NoticeText").Text = notice ?? "";
        Find<Border>("NoticePanel").Visibility = notice == null ? Visibility.Collapsed : Visibility.Visible;
        Find<TextBlock>("LastSuccess").Text = activity.LastSuccess.HasValue ? FormatLocalTime(activity.LastSuccess.Value) : "아직 기록 없음";
        TextBlock batch = Find<TextBlock>("LastBatch");
        batch.Text = "마지막 전송에서 " + activity.Count + "건 추가";
        batch.Visibility = activity.LastSuccess.HasValue ? Visibility.Visible : Visibility.Collapsed;
        var summary = new FileInfo(summaryPath);
        Find<TextBlock>("LastSummary").Text = summary.Exists ? FormatLocalTime(summary.LastWriteTime) : "아직 파일 없음";
        Find<Button>("OpenDocs").IsEnabled = GetDocumentId() != null;
        Find<Button>("OpenLog").IsEnabled = File.Exists(logPath);
    }

    private void ToggleTask()
    {
        actionError = null;
        try
        {
            dynamic task = GetTask();
            var state = (TaskState)(int)task.State;
            if (state == TaskState.Ready)
            {
                task.Run(null);
                pendingTarget = TaskState.Running;
            }
            else if (state == TaskState.Running)
            {
                task.Stop(0);
                pendingTarget = TaskState.Ready;
            }
            pendingDeadline = DateTime.UtcNow.AddSeconds(6);
        }
        catch (COMException) { actionError = "동기화 상태를 바꾸지 못했습니다. 잠시 후 다시 시도하세요."; }
        Update();
    }

    private void OpenDocument()
    {
        string id = GetDocumentId();
        actionError = null;
        try
        {
            if (id == null)
                actionError = "대상 Google 문서 설정을 확인하세요.";
            else
                Process.Start(new ProcessStartInfo("https://docs.google.com/document/d/" + id + "/edit") { UseShellExecute = true });
        }
        catch (Win32Exception) { actionError = "Google 문서를 열지 못했습니다. 기본 브라우저를 확인하세요."; }
        Update();
    }

    private void OpenLog()
    {
        actionError = null;
        try { Process.Start("notepad.exe", "\"" + logPath + "\""); }
        catch (Win32Exception) { actionError = "동기화 로그를 열지 못했습니다."; }
        Update();
    }
}
