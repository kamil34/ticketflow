# Event reminders

Everyone with a valid ticket gets an e-mail a day before the event: when, where, which seats, and a link to the tickets.

## How it works

- **Finding who.** A worker job (`Jobs:ReminderInterval`, 5 minutes) looks for tickets to events that start within 24
  hours and whose gates aren't open yet (6 hours before). A later reminder would be no use.
- **Once per holder.** The holder's tickets are marked (`tickets.RemindedFor`) and one message goes to the outbox in the
  same transaction. With two worker replicas the `xmin` check lets only one of them through.
- **Moved events.** `RemindedFor` holds the start time the reminder was about, so after a move it no longer matches and the new
  date gets its own reminder. A message about the old date that is still waiting sends nothing.
- **The e-mail** is sent by a consumer from the current data, with the usual retries and dead-letter queue. Nothing is sent when
  the event was cancelled or has started, or when the ticket was passed on; the new holder is reminded instead.
- **Not for last-minute tickets.** Whoever bought or received a ticket within the last day has just got an e-mail about it.
- The e-mail has no ticket codes, only a link to "My tickets".

Delivery is at least once: if the worker dies after the mail server accepted the e-mail but before the message is
acknowledged, it is sent again.

## Tests

`TicketReminderTests`, unit (the window, moved and cancelled events, passed-on and fresh tickets) and integration (one
e-mail for all seats, four replicas at once, moved and cancelled events).
