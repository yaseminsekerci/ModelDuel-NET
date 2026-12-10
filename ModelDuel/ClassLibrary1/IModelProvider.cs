using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ModelDuel.Core
{
   
    public interface IModelProvider
    {
        string Id { get; }
        string DisplayName { get; }
    }
}
