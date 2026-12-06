using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DesktopDashboard;

public class TodoItem : INotifyPropertyChanged
{
    private bool _isCompleted;
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";
    public string Category { get; set; } = "General";
    public DateTime ScheduledDate { get; set; } = DateTime.Today;

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string CreatedAtLabel => CreatedAt.ToString("dd MMM • hh:mm tt");

    public string CategoryColor => Category switch
    {
        "Work" => "#1E3A8A",     // Deep Blue
        "Personal" => "#065F46", // Deep Emerald
        "Study" => "#5B21B6",    // Deep Violet
        "Urgent" => "#9F1239",   // Deep Rose
        _ => "#3F3F46"           // Zinc
    };

    public bool IsCompleted
    {
        get => _isCompleted;
        set { _isCompleted = value; OnPropertyChanged(nameof(IsCompleted)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class ProjectTask : INotifyPropertyChanged
{
    private bool _isDone;
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";

    public bool IsDone
    {
        get => _isDone;
        set { _isDone = value; OnPropertyChanged(nameof(IsDone)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class ProjectItem : INotifyPropertyChanged
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public ObservableCollection<ProjectTask> Tasks { get; set; } = new();

    public double ProgressPercentage => Tasks.Count == 0
        ? 0
        : Math.Round((double)Tasks.Count(t => t.IsDone) / Tasks.Count * 100);

    public string ProgressLabel => $"{Tasks.Count(t => t.IsDone)}/{Tasks.Count} ({ProgressPercentage}%)";

    public void RefreshProgress()
    {
        OnPropertyChanged(nameof(ProgressPercentage));
        OnPropertyChanged(nameof(ProgressLabel));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class DashboardData
{
    public List<TodoItem> Todos { get; set; } = new();
    public List<ProjectItem> Projects { get; set; } = new();
    public List<WebShortcutItem> WebShortcuts { get; set; } = new();
    public List<FinanceTransaction> Transactions { get; set; } = new();
    public List<InvestmentItem> Investments { get; set; } = new();
    public List<string> ExpenseCategories { get; set; } = new()
    {
        "Food", "PG / Rent", "Travel", "Shopping", "Bills", "Salary", "Other"
    };

    private static readonly string FilePath = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "dashboard_data.json");

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(FilePath, json);
    }

    public static DashboardData Load()
    {
        if (!File.Exists(FilePath)) return new DashboardData();
        try
        {
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<DashboardData>(json) ?? new DashboardData();
        }
        catch
        {
            return new DashboardData();
        }
    }

    public List<MusicTrack> Playlist { get; set; } = new();

    // Quick notes card (autosaved)
    public string Notes { get; set; } = "";

    // Focus timer: completed focus sessions for FocusDay (yyyy-MM-dd)
    public string FocusDay { get; set; } = "";
    public int FocusSessions { get; set; } = 0;
}

public class MusicTrack
{
    public string VideoId { get; set; } = "";
    public string Title { get; set; } = "YouTube Track";
    public string Artist { get; set; } = "YouTube";
    public bool IsPlaylist { get; set; } = false;
}

public class UnreadMailItem
{
    public string Id { get; set; } = "";
    public string ThreadId { get; set; } = "";
    public string Sender { get; set; } = "";
    public string SenderEmail { get; set; } = "";
    public string Subject { get; set; } = "(No Subject)";
    public string ReceivedTime { get; set; } = "";
    public string DirectUrl => $"https://mail.google.com/mail/u/0/#inbox/{ThreadId}";

    public string Initial
    {
        get
        {
            string s = (Sender ?? "").Trim();
            return s.Length == 0 ? "?" : s.Substring(0, 1).ToUpperInvariant();
        }
    }
}

public class WebShortcutItem
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string FaviconUrl
    {
        get
        {
            if (Uri.TryCreate(Url, UriKind.Absolute, out var uri))
                return $"https://www.google.com/s2/favicons?sz=64&domain={uri.Host}";
            return "";
        }
    }
}

public class FinanceTransaction
{
    public string Title { get; set; } = "";
    public string Category { get; set; } = "Food";
    public double Amount { get; set; }
    public bool IsIncome { get; set; } = false;
    public DateTime Date { get; set; } = DateTime.Now;
    public bool HasTime { get; set; } = true;

    public string AmountLabel => IsIncome ? $"+₹{Amount:N0}" : $"-₹{Amount:N0}";
    public string AmountColor => IsIncome ? "#10B981" : "#FB7185";
    public string DateLabel => HasTime ? Date.ToString("dd MMM • hh:mm tt") : Date.ToString("dd MMM");
    public string CategoryBg => Category switch
    {
        "Food" => "#1F2E28",
        "PG / Rent" => "#2B1F2E",
        "Travel" => "#1A2936",
        "Shopping" => "#2E2419",
        "Bills" => "#2E1C22",
        "Salary" => "#133326",
        _ => "#1E2422"
    };

    public string CategoryFg => Category switch
    {
        "Food" => "#34D399",
        "PG / Rent" => "#C084FC",
        "Travel" => "#60A5FA",
        "Shopping" => "#FBBF24",
        "Bills" => "#FB7185",
        "Salary" => "#4ADE80",
        _ => "#9CA3AF"
    };
}

public class InvestmentItem
{
    public string Name { get; set; } = "";
    public string AssetType { get; set; } = "Mutual Fund";
    public double InvestedAmount { get; set; }
    public double MonthlyPlan { get; set; }

    public string AmountLabel => $"₹{InvestedAmount:N0}";
    public string PlanLabel => MonthlyPlan > 0 ? $"Plan: ₹{MonthlyPlan:N0}/mo" : "One-time";
}