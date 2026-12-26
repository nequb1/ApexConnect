using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace ApexConnect.Models
{
    public enum CheckStatus
    {
        Pending,
        Ok,
        Warning,
        Blocked,
        Error
    }

    public class EndpointCheckResult : INotifyPropertyChanged
    {
        private CheckStatus _status = CheckStatus.Pending;
        private string _systemDns = "—";
        private string _dohDns = "—";
        private string _latency = "—";
        private string _details = "Ожидание проверки...";

        public EndpointCheckResult()
        {
            Port = 443;
        }

        public string Host { get; set; }
        public string Role { get; set; }
        public int Port { get; set; }

        public CheckStatus Status
        {
            get { return _status; }
            set
            {
                _status = value;
                OnPropertyChanged("Status");
                OnPropertyChanged("StatusText");
            }
        }

        public string StatusText
        {
            get
            {
                switch (_status)
                {
                    case CheckStatus.Ok: return "Доступен";
                    case CheckStatus.Warning: return "Предупреждение";
                    case CheckStatus.Blocked: return "Заблокирован / Таймаут";
                    case CheckStatus.Error: return "Ошибка";
                    default: return "Проверка...";
                }
            }
        }

        public string SystemDns
        {
            get { return _systemDns; }
            set { _systemDns = value; OnPropertyChanged("SystemDns"); }
        }

        public string DohDns
        {
            get { return _dohDns; }
            set { _dohDns = value; OnPropertyChanged("DohDns"); }
        }

        public string Latency
        {
            get { return _latency; }
            set { _latency = value; OnPropertyChanged("Latency"); }
        }

        public string Details
        {
            get { return _details; }
            set { _details = value; OnPropertyChanged("Details"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            var handler = PropertyChanged;
            if (handler != null)
                handler(this, new PropertyChangedEventArgs(name));
        }
    }

    public class ConflictItem
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public string Severity { get; set; }
        public string Description { get; set; }
        public string TargetId { get; set; }
        public bool CanAutoFix { get; set; }
    }

    public class SteamApexInfo
    {
        public bool SteamFound { get; set; }
        public string SteamExePath { get; set; }
        public bool ApexFound { get; set; }
        public string ApexDir { get; set; }
        public string ApexExePath { get; set; }
        public string ApexDx12ExePath { get; set; }
        public string JavelinInstallerPath { get; set; }
        public string JavelinServicePath { get; set; }
        public bool IsSteamRunning { get; set; }
        public bool IsApexRunning { get; set; }
    }

    public class UpstreamProxyEntry
    {
        public string Protocol { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }

        public string DisplayName
        {
            get { return string.Format("{0}://{1}:{2}", Protocol, Host, Port); }
        }
    }

    public class AppConfig
    {
        public AppConfig()
        {
            EnableUserModeDpiProxy = true;
            EnableTgWsProxy = true;
            TgWsPort = 1443;
            TgWsSecret = "e667e2a08249e263573165bad243eca0";
            TgDcMappings = "2:149.154.167.51\n4:149.154.167.220";
            UseSystemPac = true;
            UseDohInProxy = true;
            AutoFailover = true;
            AutoRefreshAlternativesHourly = true;
            EnableApex = true;
            EnableYouTube = true;
            EnableDiscord = true;
            EnableTelegram = true;
            ProxyPort = 18080;
            TlsFragmentSize = 3;
            UseDx12 = false;
            SkipIntroVideo = true;
            ExtraLaunchArgs = "";
            UseUpstreamProxy = false;
            UpstreamType = "SOCKS5";
            UpstreamHost = "";
            UpstreamPort = 1080;
            UpstreamUser = "";
            UpstreamPass = "";
            FailoverProxyList = "socks5://127.0.0.1:1080\nsocks5://127.0.0.1:2080\nhttp://127.0.0.1:2081";
            EnableBuiltInDpiEngine = true;
            EnableGameFilterUdp = true;
            BuiltInDpiPreset = "ALT14 (v2)";
            YoutubeWsMode = "ws-4k";
            AutoSwitchDpiPreset = true;
            AutoPauseZapretForApex = false;
            AutoResumeZapretAfterApex = true;
            DisableBrowserQuic = true;
            UiFontSize = 13.5;
            UiFontFamily = "Segoe UI Variable Text";
            UiDarkTheme = false;
            WindowWidth = 1000;
            WindowHeight = 700;
            AutoStartWithWindows = true;
            StartMinimizedToTray = false;
            MinimizeToTrayOnClose = true;
            EnablePopularSites = true;
            UpdateRepoSlug = "nequb1/ApexConnect";
            ConfigVersion = 15;
        }

        public int ConfigVersion { get; set; }
        public bool DisableBrowserQuic { get; set; }
        public string UpdateRepoSlug { get; set; }
        public double UiFontSize { get; set; }
        public string UiFontFamily { get; set; }
        public bool UiDarkTheme { get; set; }
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        public bool AutoStartWithWindows { get; set; }
        public bool StartMinimizedToTray { get; set; }
        public bool MinimizeToTrayOnClose { get; set; }

        public bool EnableUserModeDpiProxy { get; set; }
        public bool EnableTgWsProxy { get; set; }
        public int TgWsPort { get; set; }
        public string TgWsSecret { get; set; }
        public string TgDcMappings { get; set; }
        public bool UseSystemPac { get; set; }
        public bool UseDohInProxy { get; set; }
        public bool AutoFailover { get; set; }
        public bool AutoRefreshAlternativesHourly { get; set; }
        public bool EnableApex { get; set; }
        public bool EnableYouTube { get; set; }
        public bool EnableDiscord { get; set; }
        public bool EnableTelegram { get; set; }
        public bool EnablePopularSites { get; set; }
        public int ProxyPort { get; set; }
        public int TlsFragmentSize { get; set; }
        public bool UseDx12 { get; set; }
        public bool SkipIntroVideo { get; set; }
        public string ExtraLaunchArgs { get; set; }
        public bool UseUpstreamProxy { get; set; }
        public string UpstreamType { get; set; }
        public string UpstreamHost { get; set; }
        public int UpstreamPort { get; set; }
        public string UpstreamUser { get; set; }
        public string UpstreamPass { get; set; }
        public string FailoverProxyList { get; set; }
        public bool EnableBuiltInDpiEngine { get; set; }
        public bool EnableGameFilterUdp { get; set; }
        public string BuiltInDpiPreset { get; set; }
        public string YoutubeWsMode { get; set; }
        public bool AutoSwitchDpiPreset { get; set; }
        public bool AutoPauseZapretForApex { get; set; }
        public bool AutoResumeZapretAfterApex { get; set; }
    }

    public class NetworkAdapterInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string CurrentDns { get; set; }
    }
}
