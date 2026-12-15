using System.Text.Json.Serialization;

namespace RF.CacheManager.Valkey.Tests.Fakers;

public class Person
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

[JsonDerivedType(typeof(Employee), "employee")]
public class Member
{
    public int Id { get; set; }
}

public class Employee : Member
{
    public string Department { get; set; } = "";
}

public class Animal
{
    public string Name { get; set; } = "";
}

public class Dog : Animal
{
    public string Breed { get; set; } = "";
}
