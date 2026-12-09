namespace NServiceBus.Persistence.NHibernate;

using System;
using System.Text.Json.Serialization;

class SubscriptionsDiagnostics : StorageSessionDiagnostics
{
    public bool? Cache { get; set; }
    public TimeSpan? EntriesCachedFor { get; set; }
}

class StorageSessionDiagnostics
{
    public bool? ConfigurationFromCode { get; set; }
    public bool? SharedConfig { get; set; }
    public bool? ConfigurationFromAppSettings { get; set; }
    public string? Dialect { get; set; }
}

[JsonSerializable(typeof(SubscriptionsDiagnostics))]
[JsonSerializable(typeof(StorageSessionDiagnostics))]
partial class DiagnosticSerializationContext : JsonSerializerContext;