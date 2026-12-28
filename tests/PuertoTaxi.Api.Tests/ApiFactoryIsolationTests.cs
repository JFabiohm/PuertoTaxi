using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Cada ApiFactory debe tener su propia configuración (límites de rate limiting,
/// base de datos) sin mutar variables de entorno del proceso ni contaminar a otros.
/// </summary>
public class ApiFactoryIsolationTests
{
    [Fact]
    public async Task Dos_factories_con_limites_distintos_no_se_contaminan()
    {
        var envBefore = Environment.GetEnvironmentVariable("App__AuthRateLimitPerMinute");

        await using var restrictive = new ApiFactory(
            authPermitLimit: 2, otpPermitLimit: 10_000, globalPermitLimit: 100_000);
        await using var generous = new ApiFactory(
            authPermitLimit: 10_000, otpPermitLimit: 10_000, globalPermitLimit: 100_000);

        // Construir los factories no debe mutar el entorno del proceso.
        Assert.Equal(envBefore, Environment.GetEnvironmentVariable("App__AuthRateLimitPerMinute"));
        Assert.Equal(2, restrictive.AuthPermitLimit);
        Assert.Equal(10_000, generous.AuthPermitLimit);

        var restrictiveClient = restrictive.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var generousClient = generous.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // El host restrictivo corta al superar su límite de 2 intentos.
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            var res = await restrictiveClient.PostAsJsonAsync("/api/auth/login", new
            {
                email = "nadie@test.local",
                password = "Mala.12345"
            });
            statuses.Add(res.StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);

        // El host generoso no heredó el límite bajo del otro factory.
        var generousLogin = await generousClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = "nadie@test.local",
            password = "Mala.12345"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, generousLogin.StatusCode);

        // Y el restrictivo mantiene su propio límite independiente.
        var stillLimited = await restrictiveClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = "nadie@test.local",
            password = "Mala.12345"
        });
        Assert.Equal(HttpStatusCode.TooManyRequests, stillLimited.StatusCode);
    }
}
