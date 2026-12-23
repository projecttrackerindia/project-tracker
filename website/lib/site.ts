// Everything you are likely to change lives here: prices, links and contact details.

/** Where the product runs. Sign-up and sign-in buttons point here. Set NEXT_PUBLIC_APP_URL at build time. */
export const APP_URL = process.env.NEXT_PUBLIC_APP_URL || 'http://localhost:5173'
export const SITE_URL = process.env.NEXT_PUBLIC_SITE_URL || 'http://localhost:3000'

export const SITE = {
  name: 'Project Tracker',
  tagline: "Know who's doing what, and who needs help.",
  description:
    'Projects, tasks, fair timesheets, team chat and a weekly report by email. Built for Indian teams, hosted in India, with privacy built in.',
  /** The one contact address for sales, billing and help. */
  supportEmail: process.env.NEXT_PUBLIC_SUPPORT_EMAIL || 'support@projecttracker.in',
  signUp: `${APP_URL}/sign-up`,
  signIn: `${APP_URL}/sign-in`,
  privacy: `${APP_URL}/legal/privacy`,
  terms: `${APP_URL}/legal/terms`,
}

export type Plan = {
  id: string; name: string; for: string; yearly: number | null; monthly: number | null; limit?: string
  cta: string; highlight?: boolean; features: string[]; everythingIn?: string
}

/** Prices in rupees per person per month, before 18% GST. */
export const PLANS: Plan[] = [
  {
    id: 'free', name: 'Free', for: 'Small teams getting started', yearly: 0, monthly: 0, limit: 'Up to 5 people',
    cta: 'Start free',
    features: ['Unlimited projects and tasks', 'List and board views', 'Timer and timesheets', 'Project chat and direct messages', 'Weekly report by email', 'Works on any phone browser'],
  },
  {
    id: 'team', name: 'Team', for: 'Growing teams that track hours', yearly: 199, monthly: 249,
    cta: 'Start free, upgrade inside', everythingIn: 'Free',
    features: ['Unlimited people', 'Timesheet approvals by manager', 'Leave and holiday calendar', 'Fair hours: targets adjust for leave and holidays', 'Festival themes by office state', 'Import tasks from Excel (CSV)', 'Email support'],
  },
  {
    id: 'business', name: 'Business', for: 'Companies with managers and offices', yearly: 399, monthly: 499, highlight: true,
    cta: 'Start free, upgrade inside', everythingIn: 'Team',
    features: ['Org chart with backup approvers', 'Hours privacy controls', 'Multiple offices and teams', 'WhatsApp timesheet reminders', 'Admin activity log', 'Company-wide hours export', 'Priority support, same working day'],
  },
  {
    id: 'enterprise', name: 'Enterprise', for: '200+ people or special needs', yearly: null, monthly: null,
    cta: 'Talk to us', everythingIn: 'Business',
    features: ['Single sign-on with Google or Microsoft (coming soon)', 'Data processing agreement', 'Custom data retention', '99.9% uptime commitment', 'Invoicing by purchase order', 'Onboarding and training for your team'],
  },
]

export const GST = 0.18
/** Builds a mailto link to support with a subject line. */
export const mailSupport = (subject: string) => `mailto:${SITE.supportEmail}?subject=${encodeURIComponent(subject)}`
