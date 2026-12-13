using System;
using System.Collections.Generic;

namespace ElevateGate.Shared
{
    public sealed class PipeRequest
    {
        public string RequestId { get; set; }
        public string Command { get; set; }
        public string Alias { get; set; }
        public List<string> Parameters { get; set; }
        public string NewPath { get; set; }
        public List<string> NewAllowedParameters { get; set; }
        public bool CheckHash { get; set; }
        public bool SkipSidCheck { get; set; }
    }
}