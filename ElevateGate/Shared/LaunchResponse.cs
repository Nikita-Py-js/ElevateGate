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

        // Для команды "list_programs"
        public List<ProgramInfo> Programs { get; set; } = new List<ProgramInfo>();
    }

    public class ProgramInfo
    {
        public string Alias { get; set; }
        public string Path { get; set; }
        public bool HasHash { get; set; }
    }
}