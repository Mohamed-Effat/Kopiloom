using Kopiloom.Protocol;

namespace Kopiloom.Agent;

/// <summary>The settings file as the agent last read it; the app asks for a reload after saving it.</summary>
sealed class AgentSettings
{
    volatile KopiloomSettings current = KopiloomSettings.Load();

    public KopiloomSettings Current => current;

    public event Action? Changed;

    public void Reload()
    {
        current = KopiloomSettings.Load();
        Changed?.Invoke();
    }
}
