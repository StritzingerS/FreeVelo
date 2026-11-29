using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FreeVelo.App;
using FreeVelo.Core.History;
using FreeVelo.Core.Plans;
using FreeVelo.Core.Training;
using FreeVelo.Core.Ui;
using FreeVelo.Net;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>The detail of one ride (from its FIT file) and the month calendar of the history.</summary>
    public sealed partial class Hud
    {
        private RideRecord _detailRide;
        private Task<RideDetail> _detailTask;
        private DateTime _calendarMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);

        private void OpenRideDetail(RideRecord ride)
        {
            _detailRide = ride;
            string path = Path.Combine(HistoryStore.RidesFolder, ride.id);
            var powerZones = AppSettings.Zones;
            var hrZones = AppSettings.HrZones;
            int ftp = ride.ftpW > 0 ? ride.ftpW : AppSettings.FtpW;
            _detailTask = Task.Run(() => File.Exists(path)
                ? RideDetail.From(FitReader.ReadActivity(File.ReadAllBytes(path)), ftp, powerZones, hrZones)
                : null);
            Navigate(Page.RideDetail);
        }

    }
}
