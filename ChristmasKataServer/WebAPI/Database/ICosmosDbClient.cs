using Microsoft.Azure.Cosmos;

namespace WebAPI.Database;

public interface ICosmosDbClient
{
    public Container Container { get;  }

    public Container Challenges { get; }

    public Container Feed { get; }
}