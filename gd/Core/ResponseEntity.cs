namespace gd.Core;

public class ResponseEntity
{
    public Object? Body { get; set; }

    public ResponseHeader Header { get; set; }

    public ResponseEntity()
    {
        Body = null;
        Header = new ResponseHeader(string.Empty, string.Empty, 0);
    }

    public ResponseEntity(Object? body, ResponseHeader header)
    {
        Body = body;
        Header = header;
    }

    public ResponseEntity(Object? body, string code, string message, Double execTime)
    {
        Body = body;
        Header = new ResponseHeader(code, message, execTime);
    }

    public ResponseEntity(Object? body, GDExCode code, Double execTime)
    {
        Body = body;
        Header = new ResponseHeader(code.Code, code.Message, execTime);
        // You can add a Source property to the ResponseEntity class if needed
    }
}

public class ResponseHeader
{
    public string Code { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public Double ExecTime { get; set; }

    public ResponseHeader(string code, string message, Double execTime)
    {
        Code = code;
        Message = message;
        ExecTime = execTime;
    }
}



