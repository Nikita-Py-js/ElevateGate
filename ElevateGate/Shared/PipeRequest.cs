using System;
using System.Collections.Generic;

namespace ElevateGate.Shared
{
    public class PipeRequest
    {
        public string RequestId { get; set; } = Guid.NewGuid().ToString("N");
        public string Command { get; set; } // "launch", "add_program", "list_programs"
        public string Alias { get; set; }
        public List<string> Parameters { get; set; } = new List<string>();

        // Для добавления новой программы
        public string NewPath { get; set; }
        public List<string> NewAllowedParameters { get; set; } = new List<string>();
        public bool CheckHash { get; set; }
    }
}