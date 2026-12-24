# CK.AppIdentity.HttpEndpoint.CKonf

The configurator's plugin of [CK.AppIdentity.HttpEndpoint](../CK.AppIdentity.HttpEndpoint/README.md) (see
[CK.CKonf.Abstractions](https://github.com/signature-opensource/CK-Engine/blob/stable/CK.CKonf.Abstractions/README.md)):
it shows the URL of the web endpoint of the parties in the architecture of the System.

The drawing of the `"HttpEndpoint"` section of a party (`HttpEndpointConfiguration`) is a `CKonfShape.Web` with its default
URL: a badge on the party. Its items are all its URLs when it has several ones (`"Urls"`, or the endpoints of
`"Kestrel"`). Without any URL (an option provides the server), the text is "HTTP".
