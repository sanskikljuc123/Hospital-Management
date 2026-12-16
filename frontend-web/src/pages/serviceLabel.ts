import type { service } from "../types/Service";
import type { ServicesStatus } from "../features/service/serviceSlice";

// The texts of RISK_REGISTER Q-155.
export const NO_SERVICES = "No services";
export const UNKNOWN_SERVICE = "Unknown service";
export const SERVICES_UNAVAILABLE = "Services unavailable";

/**
 * What the Doctors table and a doctor's View panel show for the doctor's services (Q-150, Q-153 … Q-156): their names,
 * sorted alphabetically and separated by commas; "No services" when the doctor has none; "Services unavailable" when
 * the list could not be loaded; "Unknown service" for a service the list does not have (deleted after loading);
 * nothing while the list loads, so no service reads as unknown.
 */
export const servicesLabel = (
  serviceIds: number[] | null | undefined,
  services: service[],
  status: ServicesStatus,
): string => {
  if (!serviceIds || serviceIds.length === 0) return NO_SERVICES;
  if (status === "failed") return SERVICES_UNAVAILABLE;
  if (status !== "loaded") return "";
  return serviceIds
    .map((id) => services.find((item) => item.id === id)?.name ?? UNKNOWN_SERVICE)
    .sort((a, b) => a.localeCompare(b, "en"))
    .join(", ");
};

/**
 * A patient's service, by the name the patient's own data carries (PatientDto.serviceName, Q-153, Q-154). Every patient
 * has a service, so a missing name means the service is gone, never that there is none.
 */
export const patientServiceLabel = (serviceName: string | null | undefined): string => serviceName || UNKNOWN_SERVICE;
