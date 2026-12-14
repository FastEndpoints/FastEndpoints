using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace FastEndpoints;

//WARNING: request binders are singletons. do not maintain instance state!
/// <summary>
/// the default request binder for a given request dto type
/// </summary>
/// <typeparam name="TRequest">the type of the request dto this binder will be dealing with</typeparam>
[UnconditionalSuppressMessage("aot", "IL2077"), UnconditionalSuppressMessage("aot", "IL2091"), UnconditionalSuppressMessage("aot", "IL2080"),
 UnconditionalSuppressMessage("aot", "IL2072"), UnconditionalSuppressMessage("aot", "IL2075")]
public class RequestBinder<TRequest> : IRequestBinder<TRequest> where TRequest : notnull
{
    static readonly Type _tRequest = typeof(TRequest);

    static readonly Func<object> _dtoInitializer = _tRequest.ObjectFactory();
    static readonly bool _isPlainTextRequest = Types.IPlainTextRequest.IsAssignableFrom(_tRequest);
    static readonly bool _skipModelBinding = _tRequest == Types.EmptyRequest && !_isPlainTextRequest;
    static PropCache? _fromFormProp;
    static PropCache? _fromBodyProp;
    static PropCache? _fromQueryProp;
    static readonly FrozenDictionary<string, PrimaryPropCacheEntry> _primaryProps; //key: property name
    static readonly FrozenDictionary<string, PropCache> _formFileCollectionProps;
    static readonly List<SecondaryPropCacheEntry> _fromClaimProps = [];
    static readonly List<SecondaryPropCacheEntry> _fromHeaderProps = [];
    static readonly List<SecondaryPropCacheEntry> _fromCookieProps = [];
    static readonly List<SecondaryPropCacheEntry> _hasPermissionProps = [];

    //key: claim type (OrdinalIgnoreCase); value: indices into _fromClaimProps
    static readonly FrozenDictionary<string, int[]> _claimTypeToPropIndices = FrozenDictionary<string, int[]>.Empty;

    //key: permission value (Ordinal); value: indices into _hasPermissionProps
    static readonly FrozenDictionary<string, int[]> _permissionToPropIndices = FrozenDictionary<string, int[]>.Empty;

    static RequestBinder()
    {
        // if the request dto type is an IEnumerable such as List<T>, or any class that implements IEnumerable,
        // it will be deserialized by STJ. so skip setup for this dto type.
        // otherwise, a request dto such as MyRequest<T> - which is not IEnumerable can have a value parser, so allow to proceed.
        if (_skipModelBinding || _tRequest.GetInterfaces().Contains(Types.IEnumerable))
        {
            _primaryProps = FrozenDictionary<string, PrimaryPropCacheEntry>.Empty;
            _formFileCollectionProps = FrozenDictionary<string, PropCache>.Empty;

            return;
        }

        var primaryProps = new Dictionary<string, PrimaryPropCacheEntry>(StringComparer.OrdinalIgnoreCase);
        var formFileCollectionProps = new Dictionary<string, PropCache>(StringComparer.OrdinalIgnoreCase);

        var dtoProps = _tRequest.BindableProps();

        if (dtoProps.Length == 0 && !Cfg.EpOpts.AllowEmptyRequestDtos)
        {
            throw new NotSupportedException(
                $"Only request DTOs with publicly accessible properties are supported for request binding. " +
                $"Offending type: [{_tRequest.FullName}]");
        }

        foreach (var prop in dtoProps)
        {
            if (prop.PropertyType.IsPatch())
            {
                // Never silently accept a JSON value in place of a claim, permission or other binding source.
                if (Attribute.IsDefined(prop, Types.NonJsonBindingAttribute) || Attribute.IsDefined(prop, Types.FromBodyAttribute))
                    throw new InvalidOperationException($"Patch property [{_tRequest.FullName}.{prop.Name}] must bind from a JSON field only. Remove its binding attribute.");

                continue;
            }

            if (_isPlainTextRequest && prop.Name == nameof(IPlainTextRequest.Content))
                continue; //allow other properties other than `Content` property if this is a plaintext request

            foreach (var (matcher, parser) in BindingOptions.PropertyMatchers)
            {
                if (!matcher(prop))
                    continue;

                Cfg.BndOpts.ReflectionCache.GetOrAdd(prop.PropertyType, static _ => new()).ValueParser =
                    input => parser(input, prop.PropertyType);

                break;
            }

            string? fieldName = null;
            var addPrimary = true;
            var propSetter = _tRequest.SetterForProp(prop);
            var attribs = Attribute.GetCustomAttributes(prop, true);
            Source? disabledSources = null;

            for (var i = 0; i < attribs.Length; i++)
            {
                switch (attribs[i])
                {
                    case FromFormAttribute:
                        if (_fromFormProp is not null)
                            throw new InvalidOperationException($"Only one [FromForm] attribute is allowed on [{_tRequest.FullName}].");

                        addPrimary = SetFromFormPropCache(prop, propSetter);

                        break;

                    case FromBodyAttribute:
                        if (_fromBodyProp is not null)
                            throw new InvalidOperationException($"Only one [FromBody] attribute is allowed on [{_tRequest.FullName}].");

                        addPrimary = SetFromBodyPropCache(prop, propSetter);

                        break;

                    case FromQueryAttribute:
                        if (_fromQueryProp is not null)
                            throw new InvalidOperationException($"Only one [FromQuery] attribute is allowed on [{_tRequest.FullName}].");

                        addPrimary = SetFromQueryPropCache(prop, propSetter);

                        break;

                    case FromClaimAttribute fcAtt:
                        addPrimary = AddFromClaimPropCacheEntry(fcAtt, prop, propSetter);

                        break;

                    case FromHeaderAttribute fhAtt:
                        addPrimary = AddFromHeaderPropCacheEntry(fhAtt, prop, propSetter);

                        break;

                    case FromCookieAttribute fhAtt:
                        addPrimary = AddFromCookiePropCacheEntry(fhAtt, prop, propSetter);

                        break;

                    case HasPermissionAttribute hpAtt:
                        addPrimary = AddHasPermissionPropCacheEntry(hpAtt, prop, propSetter);

                        break;

                    case BindFromAttribute bfAtt:
                        fieldName = bfAtt.Name;

                        break;

                    case DontBindAttribute dsbAtt: //this is the base type for [QueryParam], [RouteParam], [FormField]
                        disabledSources = dsbAtt.BindingSources;

                        if (dsbAtt.IsRequired)
                            IRequestBinder<TRequest>.BindRequiredProps.Add(fieldName ?? prop.FieldName());

                        break;
                }
            }

            if (prop.PropertyType.IsAssignableTo(Types.IEnumerableOfIFormFile))
            {
                AddFormFileCollectionPropCacheEntry(fieldName, prop, propSetter, formFileCollectionProps);

                continue;
            }

            {
                if (addPrimary)
                    AddPrimaryPropCacheEntry(fieldName, prop, propSetter, disabledSources, primaryProps);
            }
        }

        _primaryProps = primaryProps.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _formFileCollectionProps = formFileCollectionProps.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _claimTypeToPropIndices = BuildPropIndex(_fromClaimProps, StringComparer.OrdinalIgnoreCase);
        _permissionToPropIndices = BuildPropIndex(_hasPermissionProps, StringComparer.Ordinal);

        static FrozenDictionary<string, int[]> BuildPropIndex(List<SecondaryPropCacheEntry> props, IEqualityComparer<string> comparer)
        {
            if (props.Count == 0)
                return FrozenDictionary<string, int[]>.Empty;

            var map = new Dictionary<string, List<int>>(comparer);

            for (var i = 0; i < props.Count; i++)
            {
                if (!map.TryGetValue(props[i].Identifier, out var indices))
                    map[props[i].Identifier] = indices = [];

                indices.Add(i);
            }

            return map.ToFrozenDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray(), comparer);
        }
    }

    readonly bool _bindJsonBody;
    readonly bool _bindFormFields;
    readonly bool _bindRouteValues;
    readonly bool _bindQueryParams;
    readonly bool _bindUserClaims;
    readonly bool _bindHeaders;
    readonly bool _bindCookies;
    readonly bool _bindPermissions;

    /// <summary>
    /// default constructor which enables all binding sources
    /// </summary>
    public RequestBinder()
    {
        _bindJsonBody = true;
        _bindFormFields = true;
        _bindRouteValues = true;
        _bindQueryParams = true;
        _bindUserClaims = _fromClaimProps.Count > 0;
        _bindHeaders = _fromHeaderProps.Count > 0;
        _bindCookies = _fromCookieProps.Count > 0;
        _bindPermissions = _hasPermissionProps.Count > 0;
    }

    /// <summary>
    /// constructor accepting a bitwise combination of enums which enables only the specified binding sources
    /// </summary>
    /// <param name="enabledSources">a bitwise combination of enum values</param>
    public RequestBinder(BindingSource enabledSources)
    {
        _bindJsonBody = enabledSources.HasFlag(BindingSource.JsonBody);
        _bindFormFields = enabledSources.HasFlag(BindingSource.FormFields);
        _bindRouteValues = enabledSources.HasFlag(BindingSource.RouteValues);
        _bindQueryParams = enabledSources.HasFlag(BindingSource.QueryParams);
        _bindUserClaims = enabledSources.HasFlag(BindingSource.UserClaims) && _fromClaimProps.Count > 0;
        _bindHeaders = enabledSources.HasFlag(BindingSource.Headers) && _fromHeaderProps.Count > 0;
        _bindCookies = enabledSources.HasFlag(BindingSource.Cookies) && _fromCookieProps.Count > 0;
        _bindPermissions = enabledSources.HasFlag(BindingSource.Permissions) && _hasPermissionProps.Count > 0;
    }

    /// <summary>
    /// override this method to customize the request binding logic
    /// </summary>
    /// <param name="ctx">the request binder context which holds all the data required for binding the incoming request</param>
    /// <param name="ct">cancellation token</param>
    /// <exception cref="ValidationFailureException">thrown if any failures occur during the binding process</exception>
    public virtual async ValueTask<TRequest> BindAsync(BinderContext ctx, CancellationToken ct)
    {
        if (_skipModelBinding)
            return (TRequest)_dtoInitializer();

        var req = !_isPlainTextRequest && _bindJsonBody && ctx.HttpContext.Request.HasJsonContentType()
                      ? await BindJsonBody(ctx.HttpContext.Request, ctx.JsonSerializerContext, ct)
                      : _isPlainTextRequest
                          ? await BindPlainTextBody(ctx.HttpContext.Request)
                          : (TRequest)_dtoInitializer();

        if (_bindFormFields)
            BindFormValues(req, ctx);

        if (_bindRouteValues)
            BindRouteValues(req, ctx);

        if (_bindQueryParams)
            BindQueryParams(req, ctx);

        if (_bindUserClaims)
            BindUserClaims(req, ctx);

        if (_bindHeaders)
            BindHeaders(req, ctx);

        if (_bindCookies)
            BindCookies(req, ctx);

        if (_bindPermissions)
            BindHasPermissionProps(req, ctx);

        if (ctx.HasRequiredProperties)
        {
            foreach (var reqProp in ctx.UnboundRequiredProperties)
                ctx.ValidationFailures.Add(new(reqProp, "A value is required!"));
        }

        return ctx.ValidationFailures.Count == 0
                   ? req
                   : throw new ValidationFailureException(ctx.ValidationFailures, "Model binding failed!");
    }

    static async ValueTask<TRequest> BindJsonBody(HttpRequest httpRequest, JsonSerializerContext? serializerCtx, CancellationToken ct)
    {
        if (_fromBodyProp is null || httpRequest.Headers.ContainsKey(Constants.RoutelessTest))
            return (TRequest)(await Cfg.SerOpts.RequestDeserializer(httpRequest, _tRequest, serializerCtx, ct) ?? _dtoInitializer());

        var req = (TRequest)_dtoInitializer();

        _fromBodyProp.PropSetter(
            req,
            await Cfg.SerOpts.RequestDeserializer(httpRequest, _fromBodyProp.PropType, serializerCtx, ct));

        return req;
    }

    static async ValueTask<TRequest> BindPlainTextBody(HttpRequest request)
    {
        var req = (IPlainTextRequest)_dtoInitializer();
        var reader = new StreamReader(request.Body); //don't do `using var` here. see note below.
        req.Content = await reader.ReadToEndAsync();
        request.HttpContext.Response.RegisterForDispose(reader); //disposing the reader immediately causes the request body to also get disposed.
        if (request.Body.CanSeek)                                //EnableBuffering() is used, so rewind. form binding fails if not rewound.
            request.Body.Seek(0, SeekOrigin.Begin);

        return (TRequest)req;
    }

    static void BindFormValues(TRequest req, BinderContext ctx)
    {
        if (!ctx.HttpContext.Request.HasFormContentType || ctx.DontAutoBindForms)
            return;

        if (Cfg.BndOpts.FormExceptionTransformer is null)
        {
            IFormCollection form;

            try
            {
                form = ctx.HttpContext.Request.Form; // reading 'Form' triggers parsing
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                ctx.ValidationFailures.Add(new(Cfg.ErrOpts.GeneralErrorsField, "The request body contains malformed form data!"));

                return;
            }

            Execute(form);
        }
        else
        {
            try
            {
                Execute(ctx.HttpContext.Request.Form);
            }
            catch (Exception e)
            {
                ctx.ValidationFailures.Add(Cfg.BndOpts.FormExceptionTransformer(e));

                if (e is BadHttpRequestException { StatusCode: 413 }) //only short-circuit if it's a 413 payload size exceeded
                    throw new ValidationFailureException(ctx.ValidationFailures, "Form binding failed!");
            }
        }

        void Execute(IFormCollection form)
        {
            if (_fromFormProp is null)
            {
                BindFormFields(form);
                BindFiles(form);
            }
            else
                ComplexSourceBinder.Bind(_fromFormProp, req, form, ctx.ValidationFailures);
        }

        void BindFormFields(IFormCollection form)
        {
            foreach (var kvp in form)
            {
                Bind(req, kvp, ctx.ValidationFailures, Source.FormField);
                ctx.BoundProperties?.Add(kvp.Key);
            }
        }

        void BindFiles(IFormCollection form)
        {
            Dictionary<string, FormFileCollection>? formFileCollections =
                _formFileCollectionProps.Count > 0
                    ? new()
                    : null;

            for (var y = 0; y < form.Files.Count; y++)
            {
                var formFile = form.Files[y];
                var fieldName = formFile.BareFieldName();

                if (formFileCollections is not null && _formFileCollectionProps.ContainsKey(fieldName))
                {
                    if (formFileCollections.TryGetValue(fieldName, out var fileCollection))
                        fileCollection.Add(formFile);
                    else
                        formFileCollections[fieldName] = [formFile];

                    continue;
                }

                if (!_primaryProps.TryGetValue(formFile.Name, out var prop))
                    continue;

                if (prop.PropType == Types.IFormFile)
                    prop.PropSetter(req, formFile);
                else
                    ctx.ValidationFailures.Add(new(formFile.Name, "Files can only be bound to properties of type IFormFile!"));
            }

            if (formFileCollections is not null)
            {
                foreach (var (key, value) in formFileCollections)
                {
                    if (_formFileCollectionProps.TryGetValue(key, out var prop))
                        prop.PropSetter(req, value);
                }
            }
        }
    }

    static void BindRouteValues(TRequest req, BinderContext ctx)
    {
        if (ctx.HttpContext.Request.RouteValues.Count == 0)
            return;

        foreach (var kvp in ctx.HttpContext.Request.RouteValues)
        {
            Bind(req, new(kvp.Key, kvp.Value?.ToString()), ctx.ValidationFailures, Source.RouteParam);
            ctx.BoundProperties?.Add(kvp.Key);
        }
    }

    static void BindQueryParams(TRequest req, BinderContext ctx)
    {
        if (ctx.HttpContext.Request.Query.Count == 0)
            return;

        // skip flat primary-prop pass when none exist (e.g. pure [FromQuery] complex DTO);
        // form path already short-circuits the same way via _fromFormProp.
        if (_primaryProps.Count > 0)
        {
            foreach (var kvp in ctx.HttpContext.Request.Query)
            {
                Bind(req, kvp, ctx.ValidationFailures, Source.QueryParam);
                ctx.BoundProperties?.Add(kvp.Key);
            }
        }

        if (_fromQueryProp is not null)
            ComplexSourceBinder.Bind(_fromQueryProp, req, ctx.HttpContext.Request.Query, ctx.ValidationFailures);
    }

    static void Bind(TRequest req, KeyValuePair<string, StringValues> kvp, List<ValidationFailure> failures, Source source)
    {
        if (_primaryProps.TryGetValue(kvp.Key, out var prop) && (prop.DisabledSources & source) != source)
        {
            ParseResult res;

            try
            {
                res = prop.ValueParser(kvp.Value);
            }
            catch (JsonException ex)
            {
                throw new JsonBindException(kvp.Key, Cfg.BndOpts.FailureMessage(prop.PropType, kvp.Key, kvp.Value), ex);
            }

            if (res.IsSuccess)
                prop.PropSetter(req, res.Value);
            else
            {
                if (IsNullablePropAndInputIsAnEmptyString(kvp, prop))
                    prop.PropSetter(req, Cfg.BndOpts.UseDefaultValuesForNullableProps ? res.Value : null);
                else
                    failures.Add(new(kvp.Key, Cfg.BndOpts.FailureMessage(prop.PropType, kvp.Key, kvp.Value)));
            }
        }

        static bool IsNullablePropAndInputIsAnEmptyString(KeyValuePair<string, StringValues> kvp, PrimaryPropCacheEntry prop)
            => kvp.Value[0]?.Length == 0 && Nullable.GetUnderlyingType(prop.PropType) is not null;
    }

    static void BindUserClaims(TRequest req, BinderContext ctx)
    {
        var claimValues = new List<string>?[_fromClaimProps.Count];

        foreach (var c in ctx.HttpContext.User.Claims)
        {
            if (!_claimTypeToPropIndices.TryGetValue(c.Type, out var indices))
                continue;

            for (var j = 0; j < indices.Length; j++)
                (claimValues[indices[j]] ??= []).Add(c.Value);
        }

        for (var i = 0; i < _fromClaimProps.Count; i++)
        {
            var prop = _fromClaimProps[i];
            var values = claimValues[i];
            StringValues claimVal = default;

            if (values is not null)
            {
                claimVal = prop.IsCollection || values.Count > 1
                               ? values.ToArray()
                               : values[0];
            }

            switch (claimVal.Count)
            {
                case 0 when prop.ForbidIfMissing:
                    ctx.ValidationFailures.Add(new(prop.Identifier, "User doesn't have this claim type!"));

                    break;
                case > 0:
                {
                    var res = prop.ValueParser(claimVal);
                    prop.PropSetter(req, res.Value);

                    if (!res.IsSuccess)
                        ctx.ValidationFailures.Add(new(prop.Identifier, $"Unable to bind claim value [{claimVal}] to a [{prop.PropType.Name}] property!"));

                    break;
                }
            }
        }
    }

    static void BindHeaders(TRequest req, BinderContext ctx)
    {
        for (var i = 0; i < _fromHeaderProps.Count; i++)
        {
            var prop = _fromHeaderProps[i];
            var hdrVal = ctx.HttpContext.Request.Headers[prop.Identifier];

            switch (hdrVal.Count)
            {
                case 0 when prop.ForbidIfMissing:
                    ctx.ValidationFailures.Add(new(prop.Identifier, "This header is missing from the request!"));

                    break;
                case > 0:
                {
                    var res = prop.ValueParser(hdrVal);
                    prop.PropSetter(req, res.Value);

                    if (!res.IsSuccess)
                        ctx.ValidationFailures.Add(new(prop.Identifier, $"Unable to bind header value [{hdrVal}] to a [{prop.PropType.Name}] property!"));

                    break;
                }
            }
        }
    }

    static void BindCookies(TRequest req, BinderContext ctx)
    {
        for (var i = 0; i < _fromCookieProps.Count; i++)
        {
            var prop = _fromCookieProps[i];
            var cookieVal = ctx.HttpContext.Request.Cookies[prop.Identifier];

            switch (cookieVal)
            {
                case null when prop.ForbidIfMissing:
                    ctx.ValidationFailures.Add(new(prop.Identifier, "This cookie is missing from the request!"));

                    break;
                default:
                {
                    var res = prop.ValueParser(cookieVal);
                    prop.PropSetter(req, res.Value);

                    if (!res.IsSuccess)
                        ctx.ValidationFailures.Add(new(prop.Identifier, $"Unable to bind cookie value [{cookieVal}] to a [{prop.PropType.Name}] property!"));

                    break;
                }
            }
        }
    }

    static void BindHasPermissionProps(TRequest req, BinderContext ctx)
    {
        var matched = new bool[_hasPermissionProps.Count];

        foreach (var claim in ctx.HttpContext.User.Claims)
        {
            if (!string.Equals(claim.Type, Cfg.SecOpts.PermissionsClaimType, StringComparison.OrdinalIgnoreCase) ||
                !_permissionToPropIndices.TryGetValue(claim.Value, out var indices))
                continue;

            for (var j = 0; j < indices.Length; j++)
                matched[indices[j]] = true;
        }

        for (var i = 0; i < _hasPermissionProps.Count; i++)
        {
            var prop = _hasPermissionProps[i];
            var hasPerm = matched[i];

            switch (hasPerm)
            {
                case false when prop.ForbidIfMissing:
                    ctx.ValidationFailures.Add(new(prop.Identifier, "User doesn't have this permission!"));

                    break;
                case true:
                {
                    var res = prop.ValueParser(hasPerm.ToString());
                    prop.PropSetter(req, res.Value);

                    if (!res.IsSuccess)
                        ctx.ValidationFailures.Add(new(prop.PropName, $"Attribute [HasPermission] does not work with [{prop.PropType.Name}] properties!"));

                    break;
                }
            }
        }
    }

    static bool AddFromClaimPropCacheEntry(FromClaimAttribute att, PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        _fromClaimProps.Add(
            new()
            {
                Identifier = att.ClaimType ?? propInfo.FieldName(),
                ForbidIfMissing = att.IsRequired,
                PropType = propInfo.PropertyType,
                IsCollection = propInfo.PropertyType != Types.String && propInfo.PropertyType.GetInterfaces().Contains(Types.IEnumerable),
                ValueParser = propInfo.PropertyType.ValueParser(),
                PropSetter = compiledSetter
            });

        return !att.IsRequired; //if claim is optional, return true so it will also be added as a PropCacheEntry
    }

    static bool AddFromHeaderPropCacheEntry(FromHeaderAttribute att, PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        _fromHeaderProps.Add(
            new()
            {
                Identifier = att.HeaderName ?? propInfo.FieldName(),
                ForbidIfMissing = att.IsRequired,
                PropType = propInfo.PropertyType,
                ValueParser = propInfo.PropertyType.ValueParser(),
                PropSetter = compiledSetter
            });

        return !att.IsRequired; //if header is optional, return true so it will also be added as a PropCacheEntry;
    }

    static bool AddFromCookiePropCacheEntry(FromCookieAttribute att, PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        _fromCookieProps.Add(
            new()
            {
                Identifier = att.CookieName ?? propInfo.FieldName(),
                ForbidIfMissing = att.IsRequired,
                PropType = propInfo.PropertyType,
                ValueParser = propInfo.PropertyType.ValueParser(),
                PropSetter = compiledSetter
            });

        return !att.IsRequired; //if cookie is optional, return true so it will also be added as a PropCacheEntry;
    }

    static bool AddHasPermissionPropCacheEntry(HasPermissionAttribute att, PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        _hasPermissionProps.Add(
            new()
            {
                Identifier = att.Permission,
                ForbidIfMissing = att.IsRequired,
                PropType = propInfo.PropertyType,
                PropName = propInfo.Name,
                ValueParser = propInfo.PropertyType.ValueParser(),
                PropSetter = compiledSetter
            });

        return false; // don't allow binding from any other sources
    }

    static void AddPrimaryPropCacheEntry(string? fieldName,
                                         PropertyInfo propInfo,
                                         Action<object, object?> compiledSetter,
                                         Source? disabledSources,
                                         Dictionary<string, PrimaryPropCacheEntry> primaryProps)
    {
        primaryProps.Add(
            fieldName ?? propInfo.FieldName(),
            new()
            {
                PropType = propInfo.PropertyType,
                ValueParser = propInfo.PropertyType.ValueParser(),
                PropSetter = compiledSetter,
                DisabledSources = disabledSources
            });
    }

    static void AddFormFileCollectionPropCacheEntry(string? fieldName,
                                                    PropertyInfo propInfo,
                                                    Action<object, object?> compiledSetter,
                                                    Dictionary<string, PropCache> formFileCollectionProps)
    {
        formFileCollectionProps.Add(
            fieldName ?? propInfo.FieldName(),
            new()
            {
                PropType = propInfo.PropertyType,
                PropSetter = compiledSetter
            });
    }

    static bool SetFromFormPropCache(PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        if (Types.IEnumerable.IsAssignableFrom(propInfo.PropertyType) || !propInfo.PropertyType.IsClass)
        {
            throw new InvalidOperationException(
                $"The property [{_tRequest.FullName}.{propInfo.Name}] has to be a complex type in order to " +
                "work with the [FromForm] attribute.");
        }

        _fromFormProp = new()
        {
            PropType = propInfo.PropertyType,
            PropSetter = compiledSetter
        };

        return false;
    }

    static bool SetFromBodyPropCache(PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        _fromBodyProp = new()
        {
            PropType = propInfo.PropertyType,
            PropSetter = compiledSetter
        };

        return false;
    }

    static bool SetFromQueryPropCache(PropertyInfo propInfo, Action<object, object?> compiledSetter)
    {
        if (Types.IEnumerable.IsAssignableFrom(propInfo.PropertyType) || !propInfo.PropertyType.IsClass)
        {
            throw new InvalidOperationException(
                $"The property [{_tRequest.FullName}.{propInfo.Name}] has to be a complex type in order to " +
                "work with the [FromQuery] attribute.");
        }

        _fromQueryProp = new()
        {
            PropType = propInfo.PropertyType,
            PropSetter = compiledSetter
        };

        return false;
    }
}