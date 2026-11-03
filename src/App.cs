// The app's name and version, in one place.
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
