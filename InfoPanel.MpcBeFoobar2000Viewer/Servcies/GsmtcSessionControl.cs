using InfoPanel.MpcBeFoobar2000Viewer.Models;
using Serilog;
using System.Diagnostics;
using Windows.Media.Control;

namespace InfoPanel.MpcBeFoobar2000Viewer.Servcies
{
    internal class GsmtcSessionControl
    {
        private static readonly ILogger Logger = Serilog.Log.ForContext<MpcBeFoobar2000ViewerPlugin>();
        private static readonly ILogger PluginLogger = new DynamicLogLevelFilter(Logger);
        private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
        internal GlobalSystemMediaTransportControlsSession? CurrentSession { set; get; } = null;
        private PlayerInfo? PlayerInfo { get; set; } = null;
        internal GsmtcSessionControl()
        {
            PluginLogger.VerboseWithMethod();
        }

        internal async Task InitializeAsync(PlayerInfo playerInfo, CancellationToken cancellationToken)
        {
            PlayerInfo = playerInfo;
            await EvaluateSession(cancellationToken);
        }

        private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
        {
            DetachSession();

            CurrentSession = session;
            if (CurrentSession == null)
            {
                return;
            }

            CurrentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            CurrentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
        }

        private void DetachSession()
        {
            if (CurrentSession != null)
            {
                CurrentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                CurrentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                CurrentSession = null;
                Logger.Debug("[ConnectMediaControl] Detached from media session.");
            }
        }

        private async void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        {
            PluginLogger.Debug("[ConnectMediaControl] Media properties changed.");
            PlayerInfo!.IsUpdatePlaybackState = true;
            PlayerInfo.IsChangedMusic = true;
        }
        private async void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        {
            PluginLogger.Debug("[ConnectMediaControl] Media PlaybackInfo changed.");
            PlayerInfo!.IsUpdatePlaybackState = true;
        }

        internal async Task EvaluateSession(CancellationToken cancellationToken)
        {
            try
            {
                if (_sessionManager == null)
                {
                    _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(cancellationToken);
                }
                var allSessions = _sessionManager.GetSessions();
                if (allSessions == null || allSessions.Count == 0)
                {
                    DetachSession();
                    CurrentSession = null;
                    PluginLogger.Debug("[ConnectMediaControl] No media sessions found.");
                    return;
                }
                else
                {
                    PluginLogger.Debug("[ConnectMediaControl] Available sessions ({Count}).", allSessions.Count);
                }
                foreach (var session in allSessions)
                {
                    if (session.SourceAppUserModelId.Equals(PlayerInfo!.ProcessName, StringComparison.OrdinalIgnoreCase) && CurrentSession != session)
                    {
                        PluginLogger.Debug("[ConnectMediaControl] Found session for {PlayerName}", PlayerInfo.PlayerName);
                        AttachSession(session);
                        PlayerInfo.IsChangedMusic = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLogger.Error(ex, "[ConnectMediaControl] Error EvaluateSession.");
            }
        }


        public void Dispose()
        {
            DetachSession();

            if (_sessionManager != null)
            {
                _sessionManager = null;
            }

            PluginLogger.Debug("[ConnectMediaControl] MediaPlaybackService disposed.");
        }
    }
}
