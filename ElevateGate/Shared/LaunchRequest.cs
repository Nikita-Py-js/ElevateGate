чень опusing System;
using System.Collections.Generic;

namespace ElevateGate.Shared
{
    public sealed class LaunchRequest
    {
        public string RequestId { get; set; } = Guid.NewGuid().ToString("N");
        public string Alias { get; set; } = "";
        public List<string> Parameters { get; set; } = new List<string>();
    }
}