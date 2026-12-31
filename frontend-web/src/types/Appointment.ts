/** The statuses of an appointment (AppointmentStatus in contracts/openapi.json). */
export type AppointmentStatus = "Scheduled" | "Confirmed" | "Completed" | "Cancelled" | "NoShow";

/** An appointment as the API returns it (AppointmentDto). Times are UTC strings, kept exactly as sent (R-087). */
export type Appointment = {
  id: number;
  patientId: number;
  patientName?: string | null;
  doctorId: number;
  doctorName?: string | null;
  serviceId?: number | null;
  serviceName?: string | null;
  scheduledAt: string;
  durationMinutes: number;
  status: AppointmentStatus;
  reason?: string | null;
  notes?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  /** Raised by every stored change; a PUT sends the version it was based on (R-088). */
  version: number;
};

/** The body of POST /api/Appointment (AppointmentCreateDto). */
export type AppointmentCreate = {
  patientId: number;
  doctorId: number;
  serviceId: number | null;
  scheduledAt: string;
  durationMinutes: number;
  reason: string | null;
};

/** The body of PUT /api/Appointment/{id} (AppointmentUpdateDto): it replaces every field (R-059). */
export type AppointmentUpdate = {
  /** The version the edit was based on: any other stored version gets 409 (R-088). */
  version: number;
  doctorId: number;
  serviceId: number | null;
  scheduledAt: string;
  durationMinutes: number;
  status: AppointmentStatus;
  reason: string | null;
  notes: string | null;
};

/** The list filters of GET /api/Appointment; `from` and `to` carry an offset. */
export type AppointmentFilter = {
  patientId?: number;
  doctorId?: number;
  from?: string;
  to?: string;
  /** Only Scheduled and Confirmed ones (R-050). */
  open?: boolean;
  /** Only those of a doctor who takes no new appointments; staff only (R-055). */
  doctorInactive?: boolean;
};
