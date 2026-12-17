using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;
using NLog;
using ssoproxy.Filters;
using ssoproxy.Models;
using ssoproxy.Repository.Proxy;
using ssoproxy.Services.Auth;
using ssoproxy.Services.Proxy;

namespace ssoproxy.Controllers;

[ApiController]
[Route("api/[controller]")]
[TypeFilter(typeof(BypassIpFilter))]
public class MgrController : ControllerBase
{
    private readonly IReverseProxyConfigDao _configDao;
    private readonly IReverseProxyConfigService _reverseProxyConfigService;
    private readonly ITokenService _tokenService;
    private readonly IRouteAuthPolicyService _routeAuthPolicyService;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public MgrController(
        IReverseProxyConfigDao configDao,
        IReverseProxyConfigService reverseProxyConfigService,
        ITokenService tokenService,
        IRouteAuthPolicyService? routeAuthPolicyService = null)
    {
        _configDao = configDao;
        _reverseProxyConfigService = reverseProxyConfigService;
        _tokenService = tokenService;
        _routeAuthPolicyService = routeAuthPolicyService ?? new RouteAuthPolicyService();
    }

    /// <summary>    
    /// 取得目前的反向代理配置，從資料庫中讀取並返回為 payload。
    /// </summary>
    /// <returns></returns>
    [HttpGet("config")]
    public async Task<ActionResult<ReverseProxyConfigPayload>> GetConfig()
    {
        Profiler p = new Profiler("ssoproxy.Controllers.MgrController.GetConfig");
        _logger.Trace(p.StartLog("Loading current reverse proxy settings..."));

        var config = new ReverseProxyConfigPayload();

        config.Clusters = (await _configDao.GetClustersAsync(true))
            .Select(x => new ReverseProxyClusterModel
            {
                ClusterId = x.ClusterId,
                ClusterName = x.ClusterName,
                IsEnabled = x.IsEnabled
            })
            .ToList();

        config.Routes = (await _configDao.GetRoutesAsync(true))
            .Select(x => new ReverseProxyRouteModel
            {
                RouteName = x.RouteName,
                ClusterId = x.ClusterId,
                Order = x.Order,
                MatchPath = x.MatchPath,
                MatchHosts = x.MatchHosts,
                IsEnabled = x.IsEnabled,
                RequireToken = x.RequireToken,
                BypassPathPatterns = x.BypassPathPatterns
            })
            .ToList();

        config.Destinations = (await _configDao.GetDestinationsAsync(includeDisabled: true))
            .Select(x => new ReverseProxyDestinationModel
            {
                ClusterId = x.ClusterId,
                DestinationName = x.DestinationName,
                Address = x.Address,
                IsEnabled = x.IsEnabled
            })
            .ToList();

        _logger.Info(p.StopLog("Loaded current reverse proxy settings. result: {}"), config);

        return Ok(config);
    }


    /// <summary>    
    /// 儲存提供的反向代理配置到資料庫，並更新記憶體中的配置。
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    [HttpPost("publish")]
    public async Task<ActionResult<ReverseProxyPublishResponse>> Publish([FromBody] ReverseProxyConfigPayload request)
    {
        Profiler p = new Profiler("ssoproxy.Controllers.MgrController.Publish");
        _logger.Trace(p.StartLog("Publishing reverse proxy settings..."));
        if (request is null)
        {
            return BadRequest(new ReverseProxyPublishResponse
            {
                Success = false,
                Message = "Request payload is required."
            });
        }

        try
        {
            var validationErrors = new List<string>();
            foreach (var route in request.Routes)
            {
                var patternErrors = _routeAuthPolicyService.ValidatePatterns(route.BypassPathPatterns);
                foreach (var error in patternErrors)
                {
                    validationErrors.Add($"Route「{route.RouteName}」{error}");
                }
            }

            if (validationErrors.Count > 0)
            {
                var errorMessage = string.Join("；", validationErrors);
                _logger.Warn(p.StopLog("[MGR_PUBLISH_INVALID] Invalid route bypass patterns. Error={Error}"), errorMessage);
                return BadRequest(new ReverseProxyPublishResponse
                {
                    Success = false,
                    Message = errorMessage
                });
            }

            foreach (var cluster in request.Clusters)
            {
                await _configDao.SaveClusterAsync(new ReverseProxyClusterRecord(
                    cluster.ClusterId,
                    cluster.ClusterName,
                    cluster.IsEnabled));
            }

            foreach (var destination in request.Destinations)
            {
                await _configDao.SaveDestinationAsync(new ReverseProxyDestinationRecord(
                    destination.ClusterId,
                    destination.DestinationName,
                    destination.Address,
                    destination.IsEnabled));
            }

            foreach (var route in request.Routes)
            {
                await _configDao.SaveRouteAsync(new ReverseProxyRouteRecord(
                    route.RouteName,
                    route.ClusterId,
                    route.Order,
                    route.MatchPath,
                    route.MatchHosts,
                    route.IsEnabled,
                    route.RequireToken,
                    Util.IsEmpty(route.BypassPathPatterns) ? null : route.BypassPathPatterns!.Trim()));
            }

            await _reverseProxyConfigService.InitializeFromDatabaseAsync();

            var okResult = Ok(new ReverseProxyPublishResponse
            {
                Success = true,
                Message = "Reverse proxy settings published successfully.",
                PublishedAt = DateTimeOffset.UtcNow.ToString("O")
            });

            _logger.Info(p.StopLog("Reverse proxy settings published successfully. result: {}"), okResult.Value);

            return okResult;
        }
        catch (Exception ex)
        {
            var traceId = HttpContext?.TraceIdentifier;
            _logger.Error(ex, p.StopLog("[MGR_PUBLISH_ERROR] Failed to publish reverse proxy settings. TraceId={TraceId}"), traceId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ReverseProxyPublishResponse
            {
                Success = false,
                Message = "發布反向代理設定時發生內部錯誤，請提供 TraceId 聯繫系統管理員。",
                TraceId = traceId
            });
        }
    }

    /// <summary>
    /// 分頁查詢目前線上所有有效 idno 的 Token 清單，可依 idno 關鍵字篩選。
    /// </summary>
    [HttpGet("tokens")]
    public async Task<ResponseEntity> GetOnlineTokens(
        [FromQuery] string? idno = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100)
    {
        var profiler = new Profiler(nameof(MgrController));
        var inputParams = new { Method = nameof(GetOnlineTokens), Idno = idno, Page = page, PageSize = pageSize };
        _logger.Trace(profiler.StartLog("Querying online tokens. Input: {@Input}"), inputParams);

        try
        {
            var result = await _tokenService.GetOnlineIdnosAsync(idno, page, pageSize);
            profiler.Stop();
            var response = new ResponseEntity(result, GDExCode.Success, profiler.ExecutionTime);
            _logger.Info(profiler.StopLog("Queried online tokens. Input: {@Input}, OutputCount: {Count}"), inputParams, result.Items.Count);
            return response;
        }
        catch (GDException ex)
        {
            profiler.Stop();
            var errorCode = !Util.IsEmpty(ex.ErrorCode)
                ? ex.ErrorCode!
                : ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;
            _logger.Error(ex, profiler.StopLog("Failed to query online tokens. Input: {@Input}"), inputParams);
            return new ResponseEntity(null, errorCode, ex.Message, profiler.ExecutionTime);
        }
        catch (Exception ex)
        {
            profiler.Stop();
            _logger.Error(ex, profiler.StopLog("Unexpected error while querying online tokens. Input: {@Input}"), inputParams);
            return new ResponseEntity(null, GDExCode.InternalServerError, profiler.ExecutionTime);
        }
    }

    /// <summary>
    /// 強制將指定 idno 的所有有效 Token 設為過期失效。
    /// </summary>
    [HttpPost("tokens/revoke-idno")]
    public async Task<ResponseEntity> RevokeIdnoTokens([FromBody] RevokeIdnoRequest? request)
    {
        var profiler = new Profiler(nameof(MgrController));
        var inputParams = new { Method = nameof(RevokeIdnoTokens), Request = request };
        _logger.Trace(profiler.StartLog("Revoking tokens by idno. Input: {@Input}"), inputParams);

        try
        {
            if (request is null || Util.IsEmpty(request.Idno))
            {
                profiler.Stop();
                var invalidResponse = new ResponseEntity(null, GDExCode.InvalidInput, profiler.ExecutionTime);
                _logger.Warn(profiler.StopLog("Invalid revoke-idno request. Input: {@Input}, Output: {@Output}"), inputParams, invalidResponse);
                return invalidResponse;
            }

            var result = await _tokenService.RevokeTokensByIdnoAsync(request.Idno);
            profiler.Stop();
            var response = new ResponseEntity(result, GDExCode.Success, profiler.ExecutionTime);
            _logger.Info(profiler.StopLog("Revoked tokens by idno. Input: {@Input}, Output: {@Output}"), inputParams, response);
            return response;
        }
        catch (GDException ex)
        {
            profiler.Stop();
            var errorCode = !Util.IsEmpty(ex.ErrorCode)
                ? ex.ErrorCode!
                : ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;
            _logger.Error(ex, profiler.StopLog("Failed to revoke tokens by idno. Input: {@Input}"), inputParams);
            return new ResponseEntity(null, errorCode, ex.Message, profiler.ExecutionTime);
        }
        catch (Exception ex)
        {
            profiler.Stop();
            _logger.Error(ex, profiler.StopLog("Unexpected error while revoking tokens by idno. Input: {@Input}"), inputParams);
            return new ResponseEntity(null, GDExCode.InternalServerError, profiler.ExecutionTime);
        }
    }

    /// <summary>
    /// 強制將單筆指定 Token 設為過期失效。
    /// </summary>
    [HttpPost("tokens/revoke-token")]
    public async Task<ResponseEntity> RevokeSingleToken([FromBody] RevokeTokenRequest? request)
    {
        var profiler = new Profiler(nameof(MgrController));
        var inputParams = new { Method = nameof(RevokeSingleToken), Request = request };
        _logger.Trace(profiler.StartLog("Revoking single token. Input: {@Input}"), inputParams);

        try
        {
            var targetTokenOrId = !Util.IsEmpty(request?.TokenId)
                ? request!.TokenId
                : request?.Token;

            if (request is null || Util.IsEmpty(targetTokenOrId))
            {
                profiler.Stop();
                var invalidResponse = new ResponseEntity(null, GDExCode.InvalidInput, profiler.ExecutionTime);
                _logger.Warn(profiler.StopLog("Invalid revoke-token request. Input: {@Input}, Output: {@Output}"), inputParams, invalidResponse);
                return invalidResponse;
            }

            var result = await _tokenService.RevokeSingleTokenAsync(targetTokenOrId!);
            profiler.Stop();
            var response = new ResponseEntity(result, GDExCode.Success, profiler.ExecutionTime);
            _logger.Info(profiler.StopLog("Revoked single token. Input: {@Input}, Output: {@Output}"), inputParams, response);
            return response;
        }
        catch (GDException ex)
        {
            profiler.Stop();
            var errorCode = !Util.IsEmpty(ex.ErrorCode)
                ? ex.ErrorCode!
                : ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;
            _logger.Error(ex, profiler.StopLog("Failed to revoke single token. Input: {@Input}"), inputParams);
            return new ResponseEntity(null, errorCode, ex.Message, profiler.ExecutionTime);
        }
        catch (Exception ex)
        {
            profiler.Stop();
            _logger.Error(ex, profiler.StopLog("Unexpected error while revoking single token. Input: {@Input}"), inputParams);
            return new ResponseEntity(null, GDExCode.InternalServerError, profiler.ExecutionTime);
        }
    }
}
