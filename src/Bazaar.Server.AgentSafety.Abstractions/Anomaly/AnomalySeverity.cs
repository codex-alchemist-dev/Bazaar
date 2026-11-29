namespace Bazaar.Server.AgentSafety.Anomaly;

/// <summary>How serious an anomaly rule's finding is (doc 48 section 5.6). Each rule has a fixed severity, set by its settings.</summary>
public enum AnomalySeverity
{
    Low,
    Medium,
    High,
    Critical,
}
