using System.Text.Json;
using System.Text.Json.Serialization;

namespace Factory.Profiles;

/// <summary>
/// Source-generated JSON for profiles and test cases. No runtime reflection.
/// </summary>
/// <remarks>
/// Lenient where a model's output tends to be untidy (comments, trailing commas), strict where it matters: an unknown
/// property in a profile is an error (<see cref="JsonUnmappedMemberHandlingAttribute"/> on the records), so a
/// misspelt <c>thousandSeparator</c> fails loudly instead of being ignored.
/// </remarks>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true,
    AllowTrailingCommas = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    NewLine = "\n")]
[JsonSerializable(typeof(ImportProfile))]
[JsonSerializable(typeof(ExpectedImport))]
[JsonSerializable(typeof(IReadOnlyList<Transaction>))]
public sealed partial class ProfileJson : JsonSerializerContext;
