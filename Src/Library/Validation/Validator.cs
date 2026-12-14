using System.Linq.Expressions;
using FluentValidation;
using FluentValidation.Internal;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace FastEndpoints;

/// <summary>
/// inherit from this base class to define your dto validators
/// <para>
/// HINT: validators are registered as singletons. i.e. the same validator instance is used to validate each request for best performance. hance,
/// do not maintain state in your validators.
/// </para>
/// </summary>
/// <typeparam name="TRequest">the type of the request dto</typeparam>
[UsedImplicitly(ImplicitUseTargetFlags.WithInheritors)]
public abstract class Validator<TRequest> : AbstractValidator<TRequest>, IServiceResolverBase, IEndpointValidator where TRequest : notnull
{
    /// <summary>
    /// Defines rules for the supplied value of a JSON patch field. Omitted fields and fields with a null parent skip the entire rule.
    /// </summary>
    protected IRuleBuilderInitial<TRequest, T> RuleForPatch<T>(Expression<Func<TRequest, Patch<T>>> property)
    {
        var member = property.GetMember() ?? throw new ArgumentException("Select a patch property.", nameof(property));

        // The shared condition runs before chained When() guards. A missing parent means the field was omitted.
        var field = property.Body;
        for (var node = field as MemberExpression; node?.Expression is MemberExpression parent; node = parent)
        {
            if (!parent.Type.IsValueType || Nullable.GetUnderlyingType(parent.Type) is not null)
                field = Expression.Condition(Expression.TypeIs(parent, typeof(object)), field, Expression.Default(field.Type));
        }

        var get = Expression.Lambda<Func<TRequest, Patch<T>>>(field, property.Parameters).Compile();

        return RuleFor(x => get(x).Value)
               .Configure(rule =>
               {
                   rule.PropertyName = ValidatorOptions.Global.PropertyNameResolver(typeof(TRequest), member, property);
                   rule.SetDisplayName(_ => ValidatorOptions.Global.DisplayNameResolver(typeof(TRequest), member, property));
                   rule.ApplySharedCondition(ctx => get(ctx.InstanceToValidate).IsSet);
               });
    }

    /// <inheritdoc />
    public TService? TryResolve<TService>() where TService : class
        => ServiceResolverClient.Forward.TryResolve<TService>();

    /// <inheritdoc />
    public object? TryResolve(Type typeOfService)
        => ServiceResolverClient.Forward.TryResolve(typeOfService);

    /// <inheritdoc />
    public TService Resolve<TService>() where TService : class
        => ServiceResolverClient.Forward.Resolve<TService>();

    /// <inheritdoc />
    public object Resolve(Type typeOfService)
        => ServiceResolverClient.Forward.Resolve(typeOfService);

    /// <inheritdoc />
    public IServiceScope CreateScope()
        => ServiceResolverClient.Forward.CreateScope();

    /// <inheritdoc />
    public TService? TryResolve<TService>(string keyName) where TService : class
        => ServiceResolverClient.Forward.TryResolve<TService>(keyName);

    /// <inheritdoc />
    public object? TryResolve(Type typeOfService, string keyName)
        => ServiceResolverClient.Forward.TryResolve(typeOfService, keyName);

    /// <inheritdoc />
    public TService Resolve<TService>(string keyName) where TService : class
        => ServiceResolverClient.Forward.Resolve<TService>(keyName);

    /// <inheritdoc />
    public object Resolve(Type typeOfService, string keyName)
        => ServiceResolverClient.Forward.Resolve(typeOfService, keyName);
}
