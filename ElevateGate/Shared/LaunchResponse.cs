using System.Collections.Generic;

namespace ElevateGate.Shared
{
    public class LaunchResponse
    {
        public string RequestId { get; set; }
        public bool Success { get; set; }
        public int? ProcessId { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public bool IsAdmin { get; set; }

        public List<ProgramInfo> Programs { get; set; } = new List<ProgramInfo>();
    }

    public class ProgramInfo
    {
        public string Alias { get; set; }
        public string Path { get; set; }
        public bool HasHash { get; set; }
        public bool SkipSidCheck { get; set; }
    }
}