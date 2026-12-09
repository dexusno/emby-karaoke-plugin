using System;
using System.IO;
using Emby.Karaoke.Configuration;
using Emby.Karaoke.Core.Security;
using MediaBrowser.Common;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Drawing;

namespace Emby.Karaoke
{
    public sealed class Plugin : BasePluginSimpleUI<KaraokePluginOptions>, IHasThumbImage
    {
        public static readonly Guid PluginGuid = new Guid("8F2C7E91-4B5D-4A8E-9C3B-7D1F5A2E6C04");

        public Plugin(IApplicationHost applicationHost)
            : base(applicationHost)
        {
            Instance = this;
            EnsureStreamTokenSecret();
        }

        public static Plugin Instance { get; private set; }

        public override Guid Id => PluginGuid;

        public override string Name => "Emby Karaoke";

        public override string Description =>
            "Plays zipped CDG+MP3, loose CDG+MP3, and karaoke video files natively across all Emby TV, Web, Windows, and mobile clients via a dedicated Home Videos library.";

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public Stream GetThumbImage()
        {
            var type = GetType();
            return type.Assembly.GetManifestResourceStream(type.Namespace + ".thumb.png");
        }

        public KaraokePluginOptions GetCurrentOptions()
        {
            KaraokePluginOptions opts = GetOptions() ?? new KaraokePluginOptions();
            if (string.IsNullOrWhiteSpace(opts.StreamTokenSecret))
            {
                opts.StreamTokenSecret = StreamTokenService.GenerateNewSecret();
                SaveOptions(opts);
            }

            return opts;
        }

        protected override void OnOptionsSaved(KaraokePluginOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.StreamTokenSecret))
            {
                options.StreamTokenSecret = StreamTokenService.GenerateNewSecret();
                SaveOptions(options);
            }

            base.OnOptionsSaved(options);
        }

        private void EnsureStreamTokenSecret()
        {
            try
            {
                KaraokePluginOptions opts = GetOptions();
                if (opts != null && string.IsNullOrWhiteSpace(opts.StreamTokenSecret))
                {
                    opts.StreamTokenSecret = StreamTokenService.GenerateNewSecret();
                    SaveOptions(opts);
                }
            }
            catch
            {
                // Deferred until first explicit access if storage is not ready yet during early boot
            }
        }
    }
}
