// The app's name and version, in one place. The BarkBark.* attributes give them to the suite's
// update system (BarkBarkUpdater.cs, a copy of apps/updater/BarkBarkUpdater.cs in the BarkBark
// suite assets), with the GitHub repository and the short name of the release files.
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Name", BetterMixer.App.Name)]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Version", BetterMixer.App.Version)]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Repo", "Thmyris/better-volume-mixer")]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Short", "BetterVolumeMixer")]

namespace BetterMixer
{
    // The name people see, and the version the releases are tagged with (v1.0). The installer and
    // release\make_release.bat read Version from here. Internal names (the exe, the data folder,
    // the startup entry, the single-copy lock) stay "BetterVolumeMixer", so settings and the
    // SndVol.exe redirect carry over.
    public static class App
    {
        public const string Name = "BarkBark Better Volume Mixer";
        public const string Version = "1.0";
    }
}
