using System.Collections.Generic;

namespace ElevateGate.Config
{
    public sealed class AppConfig
    {
        public string PipeName { get; set; } = "ElevateGatePipe";
        public bool AllowAllUsers { get; set; } = false;
        public List<string> AllowedUserSids { get; set; } = new List<string>();
        public List<string> AdminUserSids { get; set; } = new List<string>();
        public List<AllowedProgram> AllowedPrograms { get; set; } = new List<AllowedProgram>();
    }

    public sealed class AllowedProgram
    {
        public string Alias { get; set; }
        public string Path { get; set; }
        public List<string> AllowedParameters { get; set; } = new List<string>();
        public bool RequiresElevation { get; set; } = true;
        public string Hash { get; set; }
        public bool SkipSidCheck { get; set; } = false;
    }
}