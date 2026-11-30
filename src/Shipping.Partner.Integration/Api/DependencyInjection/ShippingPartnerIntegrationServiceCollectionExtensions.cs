using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http.Json;
using Shipping.Partner.Integration.Api.Middleware;
using Shipping.Partner.Integration.Application.Abstractions;
using Shipping.Partner.Integration.Application.Commands;
using Shipping.Partner.Integration.Application.Configuration;
using Shipping.Partner.Integration.Application.Cqrs;
using Shipping.Partner.Integration.Application.Handlers;
using Shipping.Partner.Integration.Application.Queries;
using Shipping.Partner.Integration.Application.Results;
using Shipping.Partner.Integration.Domain.Entities;
using Shipping.Partner.Integration.Infrastructure.Repositories;
using Shipping.Partner.Integration.Infrastructure.Stores;
using Shipping.Partner.Integration.Infrastructure.Validation;
using System.Text.Json.Serialization;

namespace Shipping.Partner.Integration.Api.DependencyInjection;

public static class ShippingPartnerIntegrationServiceCollectionExtensions
{
    public static IServiceCollection AddShippingPartnerIntegration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });
        services.Configure<PartnerCredentialOptions>(
            configuration.GetSection(PartnerCredentialOptions.SectionName));
        services.AddSingleton<IShippingPartnerRepository, InMemoryShippingPartnerRepository>();
        if (configuration.GetValue<bool>("Webhooks:Enabled"))
        {
            services.AddSingleton(provider => new DurableWebhookStore(
                configuration["Webhooks:StorePath"] ?? "data/webhook-outbox.json", configuration));
            services.AddSingleton<IShipmentEventStore>(provider => provider.GetRequiredService<DurableWebhookStore>());
            services.AddHostedService<WebhookWorker>();
        }
        else
            services.AddSingleton<IShipmentEventStore, InMemoryShipmentEventStore>();
        services.AddSingleton<IShippingOrderRepository, InMemoryShippingOrderRepository>();
        services.AddSingleton<IPartnerCredentialRepository, InMemoryPartnerCredentialRepository>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IApiKeyValidator, PartnerCredentialApiKeyValidator>();
        services.AddSingleton<ICommandHandler<ConnectShippingPartnerCommand, ShippingPartnerConnection>, ConnectShippingPartnerCommandHandler>();
        services.AddSingleton<ICommandHandler<RecordShipmentEventCommand, CommandResult<ShipmentEventRecord>>, RecordShipmentEventCommandHandler>();
        services.AddSingleton<ICommandHandler<CreateShippingOrderCommand, CommandResult<ShippingOrderCreationResult>>, CreateShippingOrderCommandHandler>();
        services.AddSingleton<IQueryHandler<GetShippingPartnersQuery, IReadOnlyCollection<ShippingPartnerConnection>>, GetShippingPartnersQueryHandler>();
        services.AddSingleton<IQueryHandler<GetShippingPartnerByIdQuery, ShippingPartnerConnection?>, GetShippingPartnerByIdQueryHandler>();
        services.AddSingleton<IQueryHandler<GetShipmentEventsQuery, IReadOnlyCollection<ShipmentEventRecord>>, GetShipmentEventsQueryHandler>();
        services.AddSingleton<IQueryHandler<GetShippingOrdersQuery, IReadOnlyCollection<ShippingOrder>>, GetShippingOrdersQueryHandler>();
        services.AddSingleton<ShippingPartnerApiKeyMiddleware>();
        services.AddSingleton<IDeliveryDelayPredictor>(provider =>
        {
            var environment = provider.GetRequiredService<IHostEnvironment>();
            var path = configuration["DeliveryDelayPrediction:ModelPath"] ?? "Models/delivery-delay.zip";
            return new Shipping.Partner.Integration.Infrastructure.MachineLearning.MlNetDeliveryDelayPredictor(
                Path.GetFullPath(path, environment.ContentRootPath),
                provider.GetRequiredService<ILogger<Shipping.Partner.Integration.Infrastructure.MachineLearning.MlNetDeliveryDelayPredictor>>());
        });
        services.AddSingleton<IQueryHandler<PredictDeliveryDelayQuery, DeliveryDelayPrediction>, PredictDeliveryDelayQueryHandler>();
        services.AddAuthorization();
        return services;
    }
}
