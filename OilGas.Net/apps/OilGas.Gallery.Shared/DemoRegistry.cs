using OilGas.Gallery.Shared.Demos;

namespace OilGas.Gallery.Shared;

/// <summary>Registers every Gallery demo. Order within a stratum is display order.</summary>
internal static class DemoRegistry
{
    public static IEnumerable<Demo> Create() =>
    [
        // Surface — digital oilfield
        new HistorianDemo(),
        new ReliabilityDemo(),
        new ModbusDemo(),
        new RopOptimizationDemo(),
        new EspFailureDemo(),
        new MlForecastDemo(),
        new OpcUaDemo(),
        new AutonomyDemo(),
        // Midstream
        new FieldMapDemo(),
        new HydrateDemo(),
        new GasPipelineDemo(),
        new WaterHammerDemo(),
        new LeakDetectionDemo(),
        // Downstream
        new GasProcessingDemo(),
        new RefineryDemo(),
        // Drilling
        new WellPlanningDemo(),
        new TorqueDragDemo(),
        new HydraulicsDemo(),
        new KillSheetDemo(),
        // Reservoir & production
        new PetrophysicsDemo(),
        new BlackOilPvtDemo(),
        new PhaseEnvelopeDemo(),
        new NodalAnalysisDemo(),
        new DeclineCurveDemo(),
        new EspDesignDemo(),
        new VolumetricsDemo(),
        new WaterfloodSimulationDemo(),
        new BuckleyLeverettDemo(),
        new WellTestDemo(),
        new EclipseDeckDemo(),
        new FullyImplicitDemo(),
        new CompositionalDemo(),
        // Exploration
        new SeismicProcessingDemo(),
        new SeismicInterpretationDemo(),
        new WellTieDemo(),
        new GeoModelDemo(),
        // Basement — platform
        new NativeEngineDemo(),
        new UnitsDemo(),
        new CfdDemo(),
        new GpuMigrationDemo(),
        new DomainDecompositionDemo(),
    ];
}
