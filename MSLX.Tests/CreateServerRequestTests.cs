using System.ComponentModel.DataAnnotations;
using MSLX.SDK.Models.Instance;

namespace MSLX.Tests;

public sealed class CreateServerRequestTests
{
    [Fact]
    public void Validate_AllowsPackageFileKeyWithCoreFileKey()
    {
        var request = new CreateServerRequest
        {
            name = "pack-server",
            core = "custom-server.jar",
            minM = 1024,
            maxM = 2048,
            packageFileKey = "0123456789abcdef0123456789abcdef",
            coreFileKey = "fedcba9876543210fedcba9876543210"
        };

        var results = Validate(request);

        Assert.Empty(results);
    }

    [Fact]
    public void Validate_RejectsCoreUrlWithCoreFileKey()
    {
        var request = new CreateServerRequest
        {
            name = "pack-server",
            core = "custom-server.jar",
            minM = 1024,
            maxM = 2048,
            coreUrl = "https://example.com/server.jar",
            coreFileKey = "fedcba9876543210fedcba9876543210"
        };

        var results = Validate(request);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(CreateServerRequest.coreFileKey)));
    }

    private static List<ValidationResult> Validate(CreateServerRequest request)
    {
        var results = new List<ValidationResult>();
        var context = new ValidationContext(request);
        Validator.TryValidateObject(request, context, results, validateAllProperties: true);
        return results;
    }
}
