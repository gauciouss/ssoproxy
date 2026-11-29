using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace gd.Core;

public class RequestEntity
{

    public RequestHeader Header { get; set; } = new RequestHeader();

    public Object Body { get; set; } = new Object();


    public class RequestHeader
    {

    }
}
