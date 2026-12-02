using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The shipped-only flag file (profile-flags.json) and the tolerant reading of unknown fields in the shipped and
/// downloaded profile tables. Both exist so a field added to a profile can never make an older build throw away the
/// downloaded table (<c>RemoteProfiles.Validate</c> rejects a whole document on one bad record).
/// </summary>
public sealed class ProfileFlagsTests
{
    private const string Anv1642 = "nitro-v-16-anv16-42";

    private static DeviceIdentity Machine(string code) =>
        new() { Manufacturer = "Acer", Model = code, ModelCode = code, IsAcer = true };

    private static string RemoteDocument(string extraProfileFields = "", string extraRoot = "", string extraSensors = "") =>
        $$"""
        {
          "schemaVersion": 1,
          {{extraRoot}}
          "profiles": [
            {
              "id": "{{Anv1642}}",
              "match": { "modelCodes": [ "ANV16-42" ] },
              "sensors": { "supported": true, {{extraSensors}} "cpuTempSensor": 1 },
              {{extraProfileFields}}
              "notes": "remote copy"
            }
          ]
        }
        """;

    [Fact]
    public void TheModesFlag_IsNotInTheDownloadedTable()
    {
        // The published table is profiles.json on main, and a v1.3.9 build rejects the whole document when a record
        // carries a field it does not know. The flag therefore lives in the shipped-only file.
        Assert.DoesNotContain("modesAndTelemetryOverWmi", ProfileCatalog.ReadEmbeddedJson());
        Assert.Contains("modesAndTelemetryOverWmi", ProfileCatalog.ReadEmbeddedFlagsJson());
    }

    [Fact]
    public void TheShippedFlag_IsAppliedToTheMatchingProfile()
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out var rejections);
        Assert.Empty(rejections);
        Assert.True(catalog.Match(Machine("ANV16-42")).ModesAndTelemetryOverWmi);
        Assert.False(catalog.Match(Machine("ANV16-61")).ModesAndTelemetryOverWmi);
    }

    [Fact]
    public void TheShippedFlag_SurvivesADownloadedRecordForTheSameModel()
    {
        // The downloaded record outranks the embedded one and does not carry the flag; the model keeps it.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, RemoteDocument(), out var rejections);
        Assert.Empty(rejections);

        var profile = catalog.Match(Machine("ANV16-42"));
        Assert.Equal("remote copy", profile.Notes);
        Assert.True(profile.ModesAndTelemetryOverWmi);
    }

    [Fact]
    public void ADownloadedRecord_WithAnUnknownField_IsAcceptedAndTheFieldIsIgnored()
    {
        var json = RemoteDocument(extraProfileFields: "\"someFutureQuirk\": true,");

        Assert.True(ProfileCatalog.Validate(json, isUserFile: false, out var count, out var rejections),
            string.Join("; ", rejections));
        Assert.Equal(1, count);

        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, json, out var catalogRejections);
        Assert.Empty(catalogRejections);
        Assert.Equal("remote", catalog.Match(Machine("ANV16-42")).Source);
    }

    [Fact]
    public void ADownloadedDocument_WithAnUnknownRootOrSensorField_IsAccepted()
    {
        var json = RemoteDocument(extraRoot: "\"generatedBy\": \"x\",", extraSensors: "\"fanCount\": 2,");
        Assert.True(ProfileCatalog.Validate(json, isUserFile: false, out var count, out var rejections),
            string.Join("; ", rejections));
        Assert.Equal(1, count);
    }

    [Fact]
    public void AnUnknownMatchField_IsStillRejected()
    {
        // An unknown match rule may be a restriction (a BIOS, say). Ignoring it would apply the record to machines it
        // was written to exclude, so this one stays strict.
        const string json = """
        {
          "schemaVersion": 1,
          "profiles": [
            { "id": "x-1", "match": { "modelCodes": [ "ANV16-42" ], "biosVersions": [ "1.09" ] } }
          ]
        }
        """;
        Assert.False(ProfileCatalog.Validate(json, isUserFile: false, out _, out var rejections));
        Assert.NotEmpty(rejections);
    }

    [Theory]
    [InlineData("\"match\": \"ANV16-42\"")]
    [InlineData("\"match\": { \"modelCodes\": [ \"ANV16-42\" ] }, \"maxFanRpm\": { \"cpu\": 99999, \"gpu\": 5800 }")]
    [InlineData("\"match\": { \"modelCodes\": [ \"ANV16-42\" ] }, \"unsupportedMethods\": [ \"NoSuchMethod\" ]")]
    public void ADownloadedRecord_WithAKnownFieldOfTheWrongKind_IsStillRejected(string body)
    {
        var json = "{ \"schemaVersion\": 1, \"profiles\": [ { \"id\": \"x-1\", " + body + " } ] }";
        Assert.False(ProfileCatalog.Validate(json, isUserFile: false, out _, out var rejections));
        Assert.NotEmpty(rejections);
    }

    [Fact]
    public void ADownloadedDocument_WithABadSchemaVersion_IsStillRejected()
    {
        const string json = """{ "schemaVersion": "one", "profiles": [ { "id": "x-1", "match": { "modelCodes": [ "ANV16-42" ] } } ] }""";
        Assert.False(ProfileCatalog.Validate(json, isUserFile: false, out _, out _));
    }

    [Fact]
    public void AUserFile_WithAnUnknownField_StaysStrict()
    {
        var json = RemoteDocument(extraProfileFields: "\"someFutureQuirk\": true,");
        Assert.False(ProfileCatalog.Validate(json, isUserFile: true, out _, out var rejections));
        Assert.NotEmpty(rejections);
    }

    [Fact]
    public void AUserFile_WithAnUnknownSensorField_StaysStrict()
    {
        var json = RemoteDocument(extraSensors: "\"fanCount\": 2,");
        Assert.False(ProfileCatalog.Validate(json, isUserFile: true, out _, out _));
    }

    // ---------------------------------------------------------------- the route helper

    [Fact]
    public void Route_EmptyIdentity_IsNotDecidedYet()
    {
        var calls = 0;
        var result = ProfileRoutes.TryReadModesAndTelemetryOverWmi(new DeviceIdentity(), () => { calls++; return null!; });
        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Route_FollowsTheMatchedProfile()
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        Assert.True(ProfileRoutes.TryReadModesAndTelemetryOverWmi(Machine("ANV16-42") with { BiosVersion = "1.09" }, () => catalog));
        Assert.False(ProfileRoutes.TryReadModesAndTelemetryOverWmi(Machine("ANV16-42") with { BiosVersion = "1.10" }, () => catalog));
        Assert.False(ProfileRoutes.TryReadModesAndTelemetryOverWmi(Machine("ANV16-42"), () => catalog));
        Assert.False(ProfileRoutes.TryReadModesAndTelemetryOverWmi(Machine("AN16-41"), () => catalog));
    }

    [Fact]
    public void Route_ATableThatCannotBeRead_AnswersFalse()
    {
        Assert.False(ProfileRoutes.TryReadModesAndTelemetryOverWmi(Machine("ANV16-42"), () => throw new IOException("locked")));
    }
}
