using CounselLink.Erp.DTOs;
using Microsoft.AspNetCore.Mvc;

namespace CounselLink.Erp.Controllers;

[ApiController]
[Produces("application/json", "text/json", "text/plain")]
[ProducesResponseType<ResponseResult<object>>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ResponseResult<object>>(StatusCodes.Status503ServiceUnavailable)]
public abstract class ErpReadController : ControllerBase
{
    protected static bool IsIdentifier(string value, int maxLength)
        => value.Length > 0 && value.Length <= maxLength && value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    protected IActionResult Single<T>(List<T> rows) where T : class
        => MissingOrAmbiguous(rows.Count) ?? Success(rows[0]);

    protected IActionResult? MissingOrAmbiguous(int count) => count switch
    {
        0 => Error(StatusCodes.Status404NotFound, "enrollment_not_found"),
        1 => null,
        _ => Error(StatusCodes.Status409Conflict, "ambiguous_enrollment")
    };

    protected IActionResult Found<T>(T? data, string notFound) where T : class
        => data is null ? Error(StatusCodes.Status404NotFound, notFound) : Success(data);

    protected OkObjectResult Success<T>(T data) where T : class => Ok(new ResponseResult<T>(null, data));

    protected IActionResult Invalid() => Error(StatusCodes.Status400BadRequest, "invalid_input");

    protected ObjectResult Error(int status, string message) => StatusCode(status, new ResponseResult<object>(message, null));
}
