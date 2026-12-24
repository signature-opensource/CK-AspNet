using CK.AppIdentity;
using CK.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CK.Setup.HttpEndpoint;

/// <summary>
/// Draws the "HttpEndpoint" feature of a party: the badge is its default URL, the items are all its URLs when it has several
/// ones. Without any URL (an option provides the server), it is "HTTP".
/// </summary>
public sealed class HttpEndpointAnalyzer : ICKonfSectionAnalyzer
{
    /// <inheritdoc />
    public void Analyze( IActivityMonitor monitor, CKonfSection section, CKonfReport report )
    {
        var urls = GetUrls( section.Value, out var defaultUrl );
        var d = report.Draw( CKonfShape.Web, defaultUrl ?? "HTTP" );
        if( urls.Count > 1 )
        {
            foreach( var (url, name, path) in urls ) d.AddItem( url, name, path );
        }
    }

    // The URLs as HttpEndpointConfiguration reads them: "Urls" (one or several strings, each one may hold several URLs) or
    // the ones of the Kestrel endpoints.
    static List<(string Url, string? Name, string Path)> GetUrls( ImmutableConfigurationSection section, out string? defaultUrl )
    {
        var result = new List<(string, string?, string)>();
        var urls = section.GetSection( nameof( HttpEndpointConfiguration.Urls ) );
        foreach( var v in urls.GetChildren().Select( c => c.Value ).Prepend( urls.Value ) )
        {
            if( v == null ) continue;
            foreach( var u in v.Split( ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) ) result.Add( (u, null, urls.Path) );
        }
        defaultUrl = result.Count > 0 ? result[0].Item1 : null;
        if( defaultUrl == null )
        {
            var kestrel = section.GetSection( nameof( HttpEndpointConfiguration.Kestrel ) );
            foreach( var e in kestrel.GetSection( "Endpoints" ).GetChildren() )
            {
                if( e["Url"] is { Length: > 0 } u ) result.Add( (u, e.Key, e.Path) );
            }
            var name = section[nameof( HttpEndpointConfiguration.DefaultEndpoint )];
            defaultUrl = (name != null ? kestrel[$"Endpoints:{name}:Url"] : null) ?? (result.Count > 0 ? result[0].Item1 : null);
        }
        return result;
    }
}
