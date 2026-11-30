using CK.Core;

// The sections of the host's configuration that every host reads: the logging of Microsoft.Extensions.Logging (described
// by the schemastore's definition) and the GrandOutput of CK.Monitoring (free JSON: its reader has no model).
[assembly: ConfigurationAnchor( "Logging", SchemaUri = "https://json.schemastore.org/appsettings.json#/definitions/logging" )]
[assembly: ConfigurationAnchor( "CK-Monitoring" )]
