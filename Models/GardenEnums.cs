namespace GardenMinimal.Models;

public enum GardenLocationType
{
    FreeCompany,
    PersonalHouse,
    Apartment
}

/// <summary>Where the data shown for a patch (or for the whole service) came from.</summary>
public enum GardenDataSource
{
    Simulated,
    Live,
    Persisted
}

public enum PlantHealthState
{
    Empty,
    Healthy,
    NeedsWater,
    Wilted,
    ReadyToHarvest
}
