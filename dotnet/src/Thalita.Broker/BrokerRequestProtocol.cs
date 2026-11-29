using System.Text.Json;

namespace Thalita.Broker;

internal static class BrokerRequestProtocol
{
    private static readonly HashSet<string> AllowedProperties = new(StringComparer.Ordinal)
    {
        "Command", "TargetId", "SessionId", "SimulationOnly", "Profile",
        "OperationId", "StartupServiceStartMode", "ScheduledTaskEnabled",
        "SelectedCatalogIds", "OptimizationPlanId", "ExpectedIndex", "SelectedQuarantine"
    };

    private static readonly string[] RequiredProperties = ["Command", "TargetId", "SessionId", "SimulationOnly"];

    public static BrokerRequest Deserialize(ReadOnlyMemory<byte> payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 16
            });

            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("A requisição IPC precisa ser um objeto JSON.");

            ValidateNoDuplicateProperties(root);
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!AllowedProperties.Contains(property.Name))
                    throw new InvalidDataException("A requisição IPC contém um campo desconhecido.");
                present.Add(property.Name);
            }

            if (RequiredProperties.Any(name => !present.Contains(name)))
                throw new InvalidDataException("A requisição IPC não contém todos os campos obrigatórios.");

            JsonElement command = root.GetProperty("Command");
            if (command.ValueKind != JsonValueKind.Number || !command.TryGetInt32(out int commandValue) ||
                !Enum.IsDefined(typeof(BrokerCommandType), commandValue))
                throw new InvalidDataException("A requisição IPC contém um comando desconhecido.");

            RequireNullableString(root.GetProperty("TargetId"), "TargetId");
            RequireNullableString(root.GetProperty("SessionId"), "SessionId");
            if (root.GetProperty("SimulationOnly").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("SimulationOnly precisa ser booleano.");
            if (root.TryGetProperty("Profile", out JsonElement profile) && profile.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Profile precisa ser texto.");
            if (root.TryGetProperty("OperationId", out JsonElement operationId))
                RequireNullableString(operationId, "OperationId");
            if (root.TryGetProperty("StartupServiceStartMode", out JsonElement startMode))
                RequireNullableString(startMode, "StartupServiceStartMode");
            if (root.TryGetProperty("ScheduledTaskEnabled", out JsonElement taskEnabled) &&
                taskEnabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                throw new InvalidDataException("ScheduledTaskEnabled precisa ser booleano ou nulo.");

            ValidateNoControlCharacters(root);

            BrokerRequest? request = JsonSerializer.Deserialize<BrokerRequest>(payload.Span);
            if (request is null || !Enum.IsDefined(request.Command))
                throw new InvalidDataException("A requisição IPC não pôde ser validada.");
            return request;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("JSON da requisição IPC inválido.", ex);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("A requisição IPC contém um valor inválido.", ex);
        }
    }

    private static void RequireNullableString(JsonElement element, string name)
    {
        if (element.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new InvalidDataException($"{name} precisa ser texto ou nulo.");
    }

    private static void ValidateNoDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException("A requisição IPC contém campos duplicados.");
                ValidateNoDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray()) ValidateNoDuplicateProperties(child);
        }
    }

    private static void ValidateNoControlCharacters(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String && element.GetString() is string value && value.Any(char.IsControl))
            throw new InvalidDataException("A requisição IPC contém caractere de controle em texto.");

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.Name.Any(char.IsControl))
                    throw new InvalidDataException("A requisição IPC contém caractere de controle em um campo.");
                ValidateNoControlCharacters(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray()) ValidateNoControlCharacters(child);
        }
    }
}
