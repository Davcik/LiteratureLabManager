using System.Collections.Generic;

namespace LiteratureLabManager.Models
{
    public enum HealthLevel { Unknown, Ok, Warning, Error }

    public enum LabState { Stopped, Preparing, Starting, Running, RunningExternally, Stopping, Failed }

    /// <summary>One row of the status panel.</summary>
    public sealed record ComponentStatus(string Name, HealthLevel Level, string Detail);

    /// <summary>What the Literature Lab /api/status endpoint reports.</summary>
    public sealed class LabStatusReport
    {
        public bool OllamaReachable { get; init; }
        public string Model { get; init; } = "";
        public bool ModelAvailable { get; init; }
        public int MetadataQueue { get; init; }
        public int WikiQueue { get; init; }
        public int IndexQueue { get; init; }
        public string? CurrentPaper { get; init; }
        public string? CurrentStep { get; init; }
        public string? IndexStep { get; init; }
        public string DataDir { get; init; } = "";

        /// <summary>True while Literature Lab is reading papers or building the wiki in the background.</summary>
        public bool IsBusy => MetadataQueue + WikiQueue + IndexQueue > 0;
    }

    public sealed class OllamaStatus
    {
        public bool Reachable { get; init; }
        public IReadOnlyList<string> Models { get; init; } = new List<string>();
        public string? Error { get; init; }

        /// <summary>Same rule as app/llm.py: the exact name, or the name with ":latest".</summary>
        public bool HasModel(string name)
        {
            foreach (var m in Models)
                if (m == name || m == name + ":latest") return true;
            return false;
        }
    }

    /// <summary>Snapshot shown in the main window.</summary>
    public sealed class ApplicationStatus
    {
        public LabState LabState { get; init; }
        public LabStatusReport? Lab { get; init; }
        public OllamaStatus? Ollama { get; init; }
        public IReadOnlyList<ComponentStatus> Components { get; init; } = new List<ComponentStatus>();
    }
}
