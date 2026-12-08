using Microsoft.Azure.Cosmos;

namespace WebAPI.Database;

public class CosmosDbClient : ICosmosDbClient
{
    readonly Container _container;
    readonly Container _challenges;
    readonly Container _feed;
    public CosmosDbClient(IConfiguration configuration)
    {
        CosmosClient cosmosClient = new CosmosClient(
            configuration["accountEndpoint"],
            configuration["accountKey"]);

        var db = cosmosClient.GetDatabase("ChristmasKataServer");
        
        _container = db.GetContainer("participants");
        _challenges = db.GetContainer("challenges");
        _feed = db.GetContainer("feed");
    }

    public Container Container => _container;

    public Container Challenges => _challenges;

    public Container Feed => _feed;
}