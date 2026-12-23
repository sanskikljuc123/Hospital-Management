using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Services.AdmissionService;
using Services.AppointmentService;
using Services.AuditService;
using Services.CareTeamService;
using Services.DepartmentService;
using Services.DoctorService;
using Services.EmergencyAccessService;
using Services.Integrations;
using Services.MedicalRecordService;
using Services.NurseService;
using Services.PatientService;
using Services.ServiceService;
using Services.UserService;

namespace Services
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// Registers the business services and the external integration abstractions.
        /// The host must also register <see cref="Common.ICurrentUserContext"/>.
        /// </summary>
        public static IServiceCollection AddHospitalServices(this IServiceCollection services)
        {
            services.AddMemoryCache();
            // The clock used by business rules ("has the appointment started?"); tests replace it.
            services.TryAddSingleton(TimeProvider.System);

            services.AddScoped<IServiceService, ServiceServiceImp>();
            services.AddScoped<IPatientService, PatientServiceImp>();
            services.AddScoped<IDoctorService, DoctorServiceImp>();
            services.AddScoped<IDepartmentService, DepartmentService.DepartmentService>();
            services.AddScoped<IUserService, UserService.UserService>();
            services.AddScoped<IAppointmentService, AppointmentService.AppointmentService>();
            services.AddScoped<IMedicalRecordService, MedicalRecordService.MedicalRecordService>();
            // Stryker disable once Statement : registrations are resolved only in the API host, whose tests Stryker does not run here; CorrectionTests fail without it
            services.AddScoped<ICorrectionService, MedicalRecordService.CorrectionService>();
            services.AddScoped<ICareTeamService, CareTeamService.CareTeamService>();
            services.AddScoped<INurseService, NurseService.NurseService>();
            // Stryker disable once Statement : registrations are resolved only in the API host, whose tests Stryker does not run here; EmergencyAccessTests fail without it
            services.AddScoped<IEmergencyAccessService, EmergencyAccessService.EmergencyAccessService>();

            // Stryker disable once Statement : registrations are resolved only in the API host, whose tests Stryker does not run here; AdmissionTests fail without it
            services.AddScoped<IAdmissionService, AdmissionService.AdmissionService>();

            services.AddScoped<IAuditService, AuditService.AuditService>();

            // External integrations. Swap these registrations for real providers.
            services.AddScoped<IEmailService, LoggingEmailService>();
            services.AddScoped<ISmsService, LoggingSmsService>();

            // Outbox: side effects are recorded with the change and delivered afterwards (D-8).
            services.AddScoped<Outbox.IOutbox, Outbox.Outbox>();
            services.AddScoped<Outbox.OutboxProcessor>();
            // Delivery visibility (R-046): counters for metrics, state for the health check. IMeterFactory comes from the host.
            services.AddSingleton<Outbox.OutboxMetrics>();
            services.AddScoped<Outbox.OutboxMonitor>();
            services.AddScoped<INotificationService, NotificationService>();
            services.AddScoped<Outbox.IOutboxHandler, AppointmentNotificationHandler>();

            return services;
        }
    }
}
