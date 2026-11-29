// A small consumer that uses only the published Cdax.Core surface (doc 85 P-06). It has nothing to do with any host application.
using Cdax.Core;

var order = ComponentGraph.Order(
[
    new ComponentManifest("reports", "1.0.0", ComponentKind.Feature, ["storage"], []),
    new ComponentManifest("storage", "1.0.0", ComponentKind.Provider, [], ["storage:provider:memory"]),
]);

foreach (var manifest in order)
{
    Console.WriteLine($"start {manifest.Id} {manifest.Version}");
}

var action = PrincipalAction.Parse("service:nightly on behalf of user:alice");
Console.WriteLine($"performed by {action.Actor}, for {action.OnBehalfOf}");

return order[0].Id == "storage" && action.OnBehalfOf == Principal.User("alice") ? 0 : 1;
