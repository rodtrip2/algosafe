using System.Text.Json;
using System.Text.Json.Serialization;

namespace Algosafe.Core;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // Fin de ligne fixe : les signatures et empreintes portent sur ce JSON resérialisé. Sans elle, .NET prend celle du
        // système (\r\n sous Windows, \n ailleurs) et un fichier signé sous Windows ne se vérifierait pas ailleurs.
        NewLine = "\r\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
