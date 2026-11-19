const money = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' })
const date = new Intl.DateTimeFormat('pl-PL', { dateStyle: 'medium', timeStyle: 'short' })

export const formatMoney = (value: number) => money.format(value)
export const formatDate = (iso: string) => date.format(new Date(iso))

const time = new Intl.DateTimeFormat('pl-PL', { timeStyle: 'medium' })
export const formatTime = (iso: string) => time.format(new Date(iso))
