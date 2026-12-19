using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Translation
{
    public static class ElementIdExtensions
    {
        public static ElementId ToElementId(this ElementIdModel model)
        {
#if REVIT2023
            return new ElementId((int)model.Id);
#else
            return new ElementId(model.Id);
#endif
        }
    }
}
