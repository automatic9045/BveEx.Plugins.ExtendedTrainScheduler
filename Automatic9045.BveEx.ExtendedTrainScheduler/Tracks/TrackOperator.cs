using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

using BveTypes.ClassWrappers;
using SlimDX;
using SlimDX.Direct3D9;

using BveEx.Extensions.MapStatements;

namespace Automatic9045.BveEx.ExtendedTrainScheduler.Tracks
{
    internal class TrackOperator
    {
        private static readonly TrainInfo DummyKey = new TrainInfo();

        private readonly IReadOnlyDictionary<TrainInfo, TrackSchedule> Schedules;

        // 毎フレームのラッパー生成・辞書検索を避けるためのキャッシュ (シナリオ読込毎にクリア)
        private readonly Dictionary<object, TrainCache> TrainCaches = new Dictionary<object, TrainCache>(ReferenceComparer.Instance);
        private readonly Dictionary<string, CantList> CantCache = new Dictionary<string, CantList>();

        public bool HasSchedules => 0 < Schedules.Count;

        public TrackOperator(IReadOnlyDictionary<TrainInfo, TrackSchedule> schedules)
        {
            Schedules = schedules;
        }

        public static TrackOperator Create(IEnumerable<Statement> source, IReadOnlyDictionary<string, TrainInfo> trainInfos, Action<string, string, int, int> onError)
        {
            Validator validator = new Validator(onError);

            Dictionary<TrainInfo, TrackSchedule> schedules = source
                .GroupBy(statement =>
                {
                    MapStatement statementSource = statement.Source;

                    validator.CheckClauseLength(statementSource, 6);
                    validator.CheckFirstArgIsNotNull(statementSource, 5);

                    TrainInfo trainInfo = validator.GetTrain(statementSource, trainInfos).Info ?? DummyKey;
                    return trainInfo;
                })
                .ToDictionary(x => x.Key, TrackSchedule.FromStatements);
            schedules.Remove(DummyKey);

            foreach (KeyValuePair<TrainInfo, TrackSchedule> item in schedules)
            {
                item.Value.DefaultValue = item.Key.TrackKey;
            }

            return new TrackOperator(schedules);
        }

        public void ClearCache()
        {
            TrainCaches.Clear();
            CantCache.Clear();
        }

        public bool DrawCars(object trainSource, Matrix view)
        {
            if (!TrainCaches.TryGetValue(trainSource, out TrainCache cache))
            {
                Train train = Train.FromSource(trainSource);
                cache = Schedules.TryGetValue(train.TrainInfo, out TrackSchedule schedule) ? new TrainCache(train, schedule) : null;
                TrainCaches.Add(trainSource, cache);
            }

            if (cache is null) return false;

            Train instance = cache.Train;
            TrackSchedule trackSchedule = cache.Schedule;

            Direct3DProvider direct3DProvider = Direct3DProvider.Instance;
            Device device = direct3DProvider.Device;

            double trainLocation = instance.Location;
            VehicleLocation vehicleLocation = instance.VehicleLocation;
            DrawDistanceManager drawDistanceManager = instance.DrawDistanceManager;
            Map map = instance.Map;

            double backLimit = -drawDistanceManager.BackDrawDistance - 25;
            double frontLimit = drawDistanceManager.FrontDrawDistance + 25;
            int distanceFromVehicle = (int)Math.Floor(trainLocation - vehicleLocation.Location);
            int blockLocation = vehicleLocation.BlockIndex * 25;

            CarCache[] cars = cache.Cars;
            for (int i = 0; i < cars.Length; i++)
            {
                CarCache c = cars[i];
                if (distanceFromVehicle + c.Location + c.Span < backLimit) continue;
                if (frontLimit <= distanceFromVehicle + c.Location) continue;

                Structure car = c.Car;
                Matrix trackMatrix = c.BaseMatrix;

                double bogie1Location = trainLocation + c.Location;
                double bogie2Location = bogie1Location + Math.Max(c.Span, 1);

                string trackKey1 = trackSchedule.GetValue(bogie1Location);
                car.TrackKey = trackKey1;
                Vector3 bogie1Position = map.GetPosition(car, bogie1Location, blockLocation);

                string trackKey2 = trackSchedule.GetValue(bogie2Location);
                if (!ReferenceEquals(trackKey1, trackKey2)) car.TrackKey = trackKey2;
                Vector3 bogie2Position = map.GetPosition(car, bogie2Location, blockLocation);

                if (c.TiltsAlongCant)
                {
                    CantList cants = GetCants(map, trackKey2);
                    if (!(cants is null))
                    {
                        cants.GoTo(bogie1Location + c.Span / 2);
                        trackMatrix *= cants.Rotation;
                    }
                }
                if (!c.TiltsAlongGradient) bogie2Position.Y = bogie1Position.Y;

                trackMatrix *= CreateWorld(bogie1Position, bogie2Position);

                device.SetTransform(TransformState.World, trackMatrix * view);
                c.Model.Draw(direct3DProvider, false);
                c.Model.Draw(direct3DProvider, true);
            }

            return true;
        }

        private CantList GetCants(Map map, string trackKey)
        {
            if (trackKey is null) return null;
            if (CantCache.TryGetValue(trackKey, out CantList cants)) return cants;

            cants = map.OtherTracks.TryGetValue(trackKey, out OtherTrack track) ? track.Cants : null;

            CantCache.Add(trackKey, cants);
            return cants;
        }

        /// <summary>
        /// Matrix.Invert(Matrix.LookAtLH(eye, target, Vector3.UnitY)) と同じ行列を、汎用の逆行列計算を使わずに求めます。
        /// </summary>
        private static Matrix CreateWorld(Vector3 eye, Vector3 target)
        {
            Vector3 zAxis = Vector3.Normalize(target - eye);
            Vector3 xAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, zAxis));
            Vector3 yAxis = Vector3.Cross(zAxis, xAxis);

            Matrix result = new Matrix();
            result.M11 = xAxis.X; result.M12 = xAxis.Y; result.M13 = xAxis.Z; result.M14 = 0;
            result.M21 = yAxis.X; result.M22 = yAxis.Y; result.M23 = yAxis.Z; result.M24 = 0;
            result.M31 = zAxis.X; result.M32 = zAxis.Y; result.M33 = zAxis.Z; result.M34 = 0;
            result.M41 = eye.X; result.M42 = eye.Y; result.M43 = eye.Z; result.M44 = 1;
            return result;
        }


        private class TrainCache
        {
            public Train Train { get; }
            public TrackSchedule Schedule { get; }
            public CarCache[] Cars { get; }

            public TrainCache(Train train, TrackSchedule schedule)
            {
                Train = train;
                Schedule = schedule;
                Cars = train.TrainInfo.Structures
                    .Where(car => !(car.Model is null))
                    .Select(car => new CarCache(car))
                    .ToArray();
            }
        }

        private class CarCache
        {
            public Structure Car { get; }
            public Model Model { get; }
            public double Location { get; }
            public double Span { get; }
            public Matrix BaseMatrix { get; }
            public bool TiltsAlongCant { get; }
            public bool TiltsAlongGradient { get; }

            public CarCache(Structure car)
            {
                Car = car;
                Model = car.Model;
                Location = car.Location;
                Span = car.Span;
                TiltsAlongCant = car.TiltsAlongCant;
                TiltsAlongGradient = car.TiltsAlongGradient;

                Matrix matrix = car.Matrix;
                matrix.M41 = 0;
                matrix.M42 = 0;
                BaseMatrix = matrix;
            }
        }

        private class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
