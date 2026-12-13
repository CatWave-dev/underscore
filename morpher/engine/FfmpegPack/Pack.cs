using System.IO;

namespace FfmpegPack
{
    // ffmpeg 9.1 "essentials" build from gyan.dev (GPL v3), as downloaded and checked on 2026-12-11.
    // The numbers are constants on purpose: reading them does not load this (110 MB) assembly.
    public static class Pack
    {
        public const string Version = "9.1";
        public const long Size = 110590976;
        public const string Sha256 = "ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07";

        public static Stream Open(string name)
        {
            return typeof(Pack).Assembly.GetManifestResourceStream(name);
        }
    }
}
