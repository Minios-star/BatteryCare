using System;
using System.Reflection;

namespace BatteryCare
{
    /// <summary>Single display version for the window and release metadata.</summary>
    public static class AppVersion
    {
        public static string Display
        {
            get
            {
                var assembly = typeof(AppVersion).Assembly;
                var attributes = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                if (attributes != null && attributes.Length > 0)
                {
                    var informational = ((AssemblyInformationalVersionAttribute)attributes[0]).InformationalVersion;
                    if (!string.IsNullOrWhiteSpace(informational)) return informational;
                }
                var version = assembly.GetName().Version;
                return version == null ? "0.0.0" : version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
            }
        }
    }
}
