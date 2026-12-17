using System.Net;
using System.Text;
using GodForge.Api.Hubs;
using GodForge.Api.Routing;
using GodForge.Api.Services;
using GodForge.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace GodForge.Api;

public static class DependencyInjection
{
    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        GodForge.Infrastructure.Configuration.ProductionSecurityGuard.ValidateIfProduction(configuration, environment, requireJwt: true);

        services.AddControllers(options =>
            options.Conventions.Add(new RouteTokenTransformerConvention(new KebabCaseParameterTransformer())));
        services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var details = context.ModelState
                    .Where(entry => entry.Value?.Errors.Count > 0)
                    .ToDictionary(
                        entry => entry.Key,
                        entry => entry.Value!.Errors
                            .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                                ? "The supplied value is invalid."
                                : error.ErrorMessage)
                            .Distinct(StringComparer.Ordinal)
                            .ToArray(),
                        StringComparer.Ordinal);

                return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(
                    ApiErrorResponseFactory.Create(
                        context.HttpContext,
                        "VALIDATION_ERROR",
                        "Request validation failed.",
                        details));
            };
        });
        services.AddEndpointsApiExplorer();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<IRequestContext, HttpRequestContext>();
        services.AddSingleton<RefreshTokenCookieService>();

        var redisConnection = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            services.TryAddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redisConnection);
                options.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(options);
            });
            services.AddSingleton<IDistributedAuthRateLimiter, RedisDistributedAuthRateLimiter>();
        }
        else
        {
            if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
                throw new InvalidOperationException("A Redis connection is required for distributed authentication rate limiting outside Development/Testing.");
            services.AddSingleton<IDistributedAuthRateLimiter, DevelopmentAuthRateLimiter>();
        }

        services.AddSingleton<WorkspaceConnectionRegistry>();
        services.AddSingleton<WorkspaceRealtimeRelayService>();
        services.AddHostedService(sp => sp.GetRequiredService<WorkspaceRealtimeRelayService>());

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;

            foreach (var configuredProxy in configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
            {
                if (!IPAddress.TryParse(configuredProxy, out var proxy))
                    throw new InvalidOperationException($"ReverseProxy:KnownProxies contains invalid IP address '{configuredProxy}'.");
                options.KnownProxies.Add(proxy);
            }

            foreach (var configuredNetwork in configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
            {
                if (!System.Net.IPNetwork.TryParse(configuredNetwork, out var network))
                    throw new InvalidOperationException($"ReverseProxy:KnownNetworks contains invalid CIDR '{configuredNetwork}'.");
                options.KnownIPNetworks.Add(network);
            }
        });

        services.AddSwaggerGen(c =>
        {
            c.SchemaFilter<GodForge.Api.Contracts.StrictSettingsSchemaFilter>();
            c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
            {
                Title = "GodForge API",
                Version = "v1",
                Description = "GodForge Platform API Documentation"
            });

            c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
                Name = "Authorization",
                In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
                Scheme = "Bearer"
            });

            c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement()
            {
                {
                    new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                    {
                        Reference = new Microsoft.OpenApi.Models.OpenApiReference
                        {
                            Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        },
                        Scheme = "oauth2",
                        Name = "Bearer",
                        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                    },
                    new List<string>()
                }
            });

            var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
            var xmlPath = System.IO.Path.Combine(AppContext.BaseDirectory, xmlFile);
            if (System.IO.File.Exists(xmlPath))
            {
                c.IncludeXmlComments(xmlPath);
            }
        });

        // Configure JWT Authentication
        var jwtSettings = configuration.GetSection("Jwt").Get<GodForge.Infrastructure.Configuration.JwtSettings>() ?? new GodForge.Infrastructure.Configuration.JwtSettings();
        var jwtSecret = string.IsNullOrEmpty(jwtSettings.Secret) ? "A_TEMPORARY_KEY_FOR_REGISTRATION_THAT_WILL_FAIL_STARTUP_VALIDATION123!" : jwtSettings.Secret;
        var key = Encoding.UTF8.GetBytes(jwtSecret);

        services.AddAuthentication(x =>
        {
            x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(x =>
        {
            // Keep claim names stable across framework versions; authorization explicitly
            // consumes JWT `sub`, `sid`, `security_stamp`, `role`, and `jti` names.
            x.MapInboundClaims = false;
            x.RequireHttpsMetadata = !environment.IsDevelopment();
            x.SaveToken = true;
            x.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ValidateIssuer = true,
                ValidIssuer = jwtSettings.Issuer,
                ValidateAudience = true,
                ValidAudience = jwtSettings.Audience,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero
            };
            x.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;
                    if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/workspace"))
                    {
                        context.Token = accessToken;
                    }
                    return Task.CompletedTask;
                },
                OnTokenValidated = async context =>
                {
                    var principal = context.Principal;
                    var userIdValue = principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                        ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                    var securityStamp = principal?.FindFirst("security_stamp")?.Value;
                    var sessionIdValue = principal?.FindFirst("sid")?.Value;

                    if (!Guid.TryParse(userIdValue, out var userId) ||
                        !Guid.TryParse(sessionIdValue, out var sessionId) ||
                        string.IsNullOrWhiteSpace(securityStamp))
                    {
                        context.Fail("The token is missing required identity claims.");
                        return;
                    }

                    var sessionValidation = context.HttpContext.RequestServices.GetRequiredService<ISessionValidationService>();
                    var clock = context.HttpContext.RequestServices.GetRequiredService<IClock>();
                    if (!await sessionValidation.IsValidAsync(
                            sessionId,
                            userId,
                            securityStamp,
                            clock.UtcNow,
                            context.HttpContext.RequestAborted))
                    {
                        context.Fail("The token is no longer valid for this account or session.");
                        return;
                    }

                    var blacklistService = context.HttpContext.RequestServices.GetRequiredService<ITokenBlacklistService>();
                    var jti = principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
                    if (!string.IsNullOrEmpty(jti) &&
                        await blacklistService.IsBlacklistedAsync(jti, context.HttpContext.RequestAborted))
                    {
                        context.Fail("This token has been revoked.");
                    }
                },
                OnChallenge = async context =>
                {
                    context.HandleResponse();
                    await ApiErrorResponseWriter.WriteAsync(
                        context.HttpContext,
                        StatusCodes.Status401Unauthorized,
                        "UNAUTHORIZED",
                        "Authentication is required.",
                        context.HttpContext.RequestAborted);
                },
                OnForbidden = context => ApiErrorResponseWriter.WriteAsync(
                    context.HttpContext,
                    StatusCodes.Status403Forbidden,
                    "SECURITY_FORBIDDEN",
                    "You do not have permission to perform this operation.",
                    context.HttpContext.RequestAborted)
            };
        });

        services.AddAuthorization();

        services.AddCors();
        services.AddOptions<CorsOptions>()
            .Configure<IConfiguration, IHostEnvironment>((options, config, env) =>
            {
                var allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                var frontendBaseUrl = config["Frontend:BaseUrl"] ?? "http://localhost:5173";
                if (Uri.TryCreate(frontendBaseUrl, UriKind.Absolute, out var frontendUri))
                {
                    allowedOrigins.Add(frontendUri.GetLeftPart(UriPartial.Authority));
                }
                else
                {
                    allowedOrigins.Add("http://localhost:5173");
                }

                var configuredAllowedOrigins = config.GetSection("Frontend:AllowedOrigins").Get<string[]>() ?? [];
                foreach (var origin in configuredAllowedOrigins)
                {
                    if (Uri.TryCreate(origin, UriKind.Absolute, out var parsedOrigin))
                    {
                        allowedOrigins.Add(parsedOrigin.GetLeftPart(UriPartial.Authority));
                    }
                }

                options.AddPolicy("CorsPolicy", policy =>
                {
                    if (env.IsDevelopment())
                    {
                        policy.SetIsOriginAllowed(origin =>
                        {
                            if (string.IsNullOrWhiteSpace(origin))
                                return false;

                            if (allowedOrigins.Contains(origin))
                                return true;

                            if (Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                            {
                                return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                                    && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase));
                            }

                            return false;
                        })
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .AllowCredentials()
                        .WithExposedHeaders(
                            "X-GodForge-Media-Source",
                            "X-GodForge-Content-Sha256",
                            "X-GodForge-Cache-Hit",
                            "X-GodForge-Media-Width",
                            "X-GodForge-Media-Height",
                            "Content-Disposition");
                    }
                    else
                    {
                        policy.WithOrigins(allowedOrigins.ToArray())
                              .AllowAnyHeader()
                              .AllowAnyMethod()
                              .AllowCredentials()
                              .WithExposedHeaders(
                                  "X-GodForge-Media-Source",
                                  "X-GodForge-Content-Sha256",
                                  "X-GodForge-Cache-Hit",
                                  "X-GodForge-Media-Width",
                                  "X-GodForge-Media-Height",
                                  "Content-Disposition");
                    }
                });
            });

        return services;
    }

}
